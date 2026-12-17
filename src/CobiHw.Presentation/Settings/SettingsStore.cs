using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CobiHw.Presentation.Settings;

/// <summary>
/// Reads and writes cobihw.settings.json next to the executable, with one profile per computer and Windows user.
/// </summary>
/// <remarks>The file format, the locking and the profiles of other computers are handled by <see cref="ProfileFile"/>.</remarks>
public sealed class SettingsStore
{
    private const string FileName = "cobihw.settings.json";
    // 2 = { Format, Profiles[] }; version 1 was a single AppSettings object.
    private const int FormatVersion = 2;

    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(250);

    private readonly ProfileFile _file;
    // Last saved content, to skip writes when nothing changed.
    private byte[]? _lastWritten;

    private SettingsStore(string filePath, ProfileIdentity identity, bool folderWritable)
    {
        _file = new ProfileFile(filePath, identity, FormatVersion, "Settings", UpgradeSingleObject);
        Identity = identity;
        FolderWritable = folderWritable;
    }

    /// <summary>Full path of the settings file.</summary>
    public string FilePath => _file.FilePath;

    /// <summary>Whether saving is possible, decided by the last load.</summary>
    public SettingsAccess Access { get; private set; } = SettingsAccess.Writable;

    /// <summary>True when changes can't be saved.</summary>
    public bool IsReadOnly => Access != SettingsAccess.Writable;

    /// <summary>
    /// Sections of this profile that the last load found damaged, by their names in the file: what couldn't be read went
    /// back to its defaults, and the file was copied to <see cref="InvalidCopyPath"/> first. Empty when nothing was.
    /// </summary>
    public IReadOnlyList<string> RepairedSections { get; private set; } = [];

    /// <summary>True when the last load repaired this profile.</summary>
    public bool RepairedOnLoad => RepairedSections.Count > 0;

    /// <summary>Full path of the copy kept when the file is damaged.</summary>
    public string InvalidCopyPath => _file.InvalidCopyPath;

    /// <summary>Profile of this computer and user, shared with the other files kept next to the settings.</summary>
    internal ProfileIdentity Identity { get; }

    /// <summary>Whether the settings folder accepted a test file when the store was created.</summary>
    internal bool FolderWritable { get; }

    /// <summary>Store for an explicit path (used by tests).</summary>
    public static SettingsStore At(string filePath, ProfileIdentity identity) =>
        new(Path.GetFullPath(filePath), identity, folderWritable: true);

    /// <summary>Store next to the executable, so the app stays portable.</summary>
    public static SettingsStore CreateBesideExecutable(ProfileIdentity identity)
    {
        string executableDirectory = AppContext.BaseDirectory;
        return new SettingsStore(Path.Combine(executableDirectory, FileName), identity, ProfileFile.IsWritable(executableDirectory));
    }

    /// <summary>Store in a per-user settings folder, created when missing (on Linux, ~/.config/cobihw).</summary>
    /// <param name="folder">Folder for the settings file.</param>
    /// <param name="identity">Profile of this computer and user.</param>
    public static SettingsStore InFolder(string folder, ProfileIdentity identity)
    {
        string path = ProfileFile.PrepareFolder(folder, out bool writable);
        return new SettingsStore(Path.Combine(path, FileName), identity, writable);
    }

    /// <summary>Loads this profile without waiting for a busy file.</summary>
    public AppSettings Load() => Load(TimeSpan.Zero);

    /// <summary>Loads this profile, retrying while another process holds the file.</summary>
    /// <param name="patience">How long to keep retrying.</param>
    /// <returns>The settings; defaults (and read-only access) if the file stays busy.</returns>
    public AppSettings Load(TimeSpan patience)
    {
        long deadline = Environment.TickCount64 + (long)patience.TotalMilliseconds;

        while (true)
        {
            if (_file.Load() is List<JsonObject> profiles)
            {
                Access = _file.IsNewerFormat ? SettingsAccess.NewerFormat
                    : FolderWritable ? SettingsAccess.Writable
                    : SettingsAccess.FolderNotWritable;
                AppSettings settings = OwnSettings(profiles);
                // A repaired profile differs from the file, so the next save has to write it even if nothing else changes.
                _lastWritten = RepairedOnLoad ? null : Serialize(settings);
                return settings;
            }

            if (Environment.TickCount64 >= deadline)
            {
                Access = FolderWritable ? SettingsAccess.FileInUse : SettingsAccess.FolderNotWritable;
                return new AppSettings();
            }

            Thread.Sleep(RetryDelay);
        }
    }

    /// <summary>True when the file can be read right now.</summary>
    public bool CanRead() => _file.TryRead() is not null;

    /// <summary>Saves this profile, keeping the other profiles in the file.</summary>
    /// <returns>False when read-only or the file is busy.</returns>
    public bool Save(AppSettings settings)
    {
        if (IsReadOnly)
        {
            return false;
        }

        byte[] content = Serialize(settings);

        if (_lastWritten is not null && content.AsSpan().SequenceEqual(_lastWritten))
        {
            return true;
        }

        if (!_file.Rewrite(profiles => _file.ReplaceOwn(profiles, OwnProfile(settings))))
        {
            return false;
        }

        _lastWritten = content;
        return true;
    }

    /// <summary>Saves, retrying while the file is busy (used on exit).</summary>
    public bool Save(AppSettings settings, TimeSpan patience)
    {
        long deadline = Environment.TickCount64 + (long)patience.TotalMilliseconds;

        while (!Save(settings))
        {
            if (IsReadOnly || Environment.TickCount64 >= deadline)
            {
                return false;
            }

            Thread.Sleep(RetryDelay);
        }

        return true;
    }

    /// <summary>Profiles of other computers and users in the file.</summary>
    public IReadOnlyList<StoredProfile> ListOtherProfiles()
    {
        IReadOnlyList<JsonObject> profiles = _file.TryRead() ?? _file.Known;

        return [.. profiles
            .Where(profile => !_file.IsOwn(profile))
            .Select(profile => new StoredProfile(
                ProfileFile.Text(profile, "Computer") ?? string.Empty,
                ProfileFile.Text(profile, "UserName") ?? string.Empty,
                ProfileFile.LastUsed(profile)))];
    }

    /// <summary>Keeps only this profile in the file.</summary>
    public bool RemoveOtherProfiles(AppSettings settings)
    {
        if (IsReadOnly || !_file.Rewrite(_ => [OwnProfile(settings)]))
        {
            return false;
        }

        _lastWritten = Serialize(settings);
        return true;
    }

    // No own profile yet: start from the most recently used one. A damaged own profile is copied aside before the next
    // save replaces it; a newer version's file is only read, so nothing is copied and there's nothing to report.
    private AppSettings OwnSettings(List<JsonObject> profiles)
    {
        RepairedSections = [];

        if (profiles.FirstOrDefault(_file.IsOwn) is JsonObject own)
        {
            AppSettings settings = JsonRepair.ReadBySection<AppSettings>(_file.ContentOf(own), out IReadOnlyList<string> damaged);

            if (damaged.Count > 0 && !_file.IsNewerFormat)
            {
                _file.KeepCopyAsInvalid();
                RepairedSections = damaged;
            }

            return settings;
        }

        JsonObject? latest = profiles.OrderByDescending(ProfileFile.LastUsed).FirstOrDefault();
        return latest is null ? new AppSettings() : JsonRepair.ReadBySection<AppSettings>(_file.ContentOf(latest), out _).ForNewComputer();
    }

    private JsonObject OwnProfile(AppSettings settings) =>
        _file.Own(JsonSerializer.SerializeToNode(settings, ProfileFile.JsonOptions));

    // Format 1 file, from before the first release: its settings become this computer's profile.
    private static JsonNode? UpgradeSingleObject(JsonNode? root) =>
        JsonSerializer.SerializeToNode(JsonRepair.ReadBySection<AppSettings>(root, out _), ProfileFile.JsonOptions);

    private static byte[] Serialize(AppSettings settings) => JsonSerializer.SerializeToUtf8Bytes(settings, ProfileFile.JsonOptions);
}
