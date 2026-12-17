using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace CobiHw.Presentation.Settings;

/// <summary>
/// A JSON file shared by several computers and users, one profile each: <c>{ Format, Profiles[] }</c>, where every
/// profile carries who it belongs to and its content under one property.
/// </summary>
/// <remarks>
/// Writes go to a temporary file that replaces the original, under a lock file, so a crash or a second
/// process can't leave a half-written file.
/// Profiles of other computers are kept as raw JSON, so newer fields written by another version survive.
/// A file whose "Format" is newer than this version's is read but never written: this version can't know what it would lose.
/// </remarks>
internal sealed class ProfileFile
{
    /// <summary>
    /// How every file of the app is written and read: indented, enums by name. Reading is strict (no null where the type
    /// doesn't allow it, no missing constructor parameter, no enum as a number), and <see cref="JsonRepair"/> decides what
    /// to keep when a file breaks those rules.
    /// </summary>
    /// <remarks>
    /// The resolver is set here because <see cref="JsonRepair"/> asks for type metadata before the first read or write,
    /// and the options only get the default one from the serializer itself.
    /// </remarks>
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        WriteIndented = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) },
    };

    private readonly ProfileIdentity _identity;
    private readonly int _formatVersion;
    private readonly string _contentName;
    private readonly Func<JsonNode?, JsonNode?>? _upgrade;

    /// <summary>A profile file; nothing is read until asked.</summary>
    /// <param name="filePath">Full path of the file.</param>
    /// <param name="identity">Profile of this computer and user.</param>
    /// <param name="formatVersion">Written to "Format".</param>
    /// <param name="contentName">Property of a profile that holds its content, e.g. "Settings".</param>
    /// <param name="upgrade">
    /// Turns a file from before profiles into this computer's content; without it, such a file is set aside as invalid.
    /// </param>
    public ProfileFile(string filePath, ProfileIdentity identity, int formatVersion, string contentName, Func<JsonNode?, JsonNode?>? upgrade = null)
    {
        FilePath = filePath;
        _identity = identity;
        _formatVersion = formatVersion;
        _contentName = contentName;
        _upgrade = upgrade;
    }

    /// <summary>Full path of the file.</summary>
    public string FilePath { get; }

    /// <summary>Where a damaged or unreadable file is copied or moved: next to it, with ".invalid" added.</summary>
    public string InvalidCopyPath => FilePath + ".invalid";

    /// <summary>Profiles as last read or written, for when the file can't be read now.</summary>
    public IReadOnlyList<JsonObject> Known { get; private set; } = [];

    /// <summary>True when the file last read was written by a newer version, in a format this one doesn't write.</summary>
    public bool IsNewerFormat { get; private set; }

    /// <summary>Reads every profile.</summary>
    /// <returns>Null when another process holds the file; empty when there's no file yet, or an invalid one that was set aside.</returns>
    public List<JsonObject>? TryRead()
    {
        IsNewerFormat = false;

        if (!File.Exists(FilePath))
        {
            return [];
        }

        try
        {
            JsonNode? root = JsonNode.Parse(File.ReadAllBytes(FilePath));

            if (root is JsonObject document && document["Profiles"] is JsonArray profiles)
            {
                IsNewerFormat = document["Format"] is JsonValue format && format.TryGetValue(out int version) && version > _formatVersion;
                return [.. profiles.OfType<JsonObject>().Select(profile => profile.DeepClone().AsObject())];
            }

            if (_upgrade is null)
            {
                SetAsideInvalidFile();
                return [];
            }

            return [Own(_upgrade(root))];
        }
        catch (JsonException)
        {
            SetAsideInvalidFile();
            return [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Reads every profile and remembers them as <see cref="Known"/>.</summary>
    /// <returns>Null when another process holds the file.</returns>
    public List<JsonObject>? Load()
    {
        List<JsonObject>? profiles = TryRead();

        if (profiles is not null)
        {
            Known = profiles;
        }

        return profiles;
    }

    /// <summary>Read-modify-write under the lock file, re-reading first so changes from another instance aren't lost.</summary>
    /// <param name="change">Gets the profiles in the file now and returns the profiles to write.</param>
    /// <returns>False when the file is busy, can't be written, or is in a newer format.</returns>
    public bool Rewrite(Func<List<JsonObject>, List<JsonObject>> change)
    {
        string temporaryPath = FilePath + ".tmp";

        try
        {
            // FileShare.None makes this an exclusive lock between processes; DeleteOnClose removes it afterwards.
            using FileStream gate = new(FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);

            if (TryRead() is not List<JsonObject> current || IsNewerFormat)
            {
                return false;
            }

            List<JsonObject> profiles = change(current);
            var document = new JsonObject
            {
                ["Format"] = _formatVersion,
                ["Profiles"] = new JsonArray([.. profiles]),
            };

            using (FileStream stream = File.Create(temporaryPath))
            {
                stream.Write(JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions));
                stream.Flush(flushToDisk: true);
            }

            // Replacing in one step means readers see either the old file or the new one, never a partial one.
            File.Move(temporaryPath, FilePath, overwrite: true);
            Known = [.. profiles.Select(profile => profile.DeepClone().AsObject())];
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            DeleteQuietly(temporaryPath);
            return false;
        }
    }

    /// <summary>This computer's profile with <paramref name="content"/>, stamped as used now.</summary>
    public JsonObject Own(JsonNode? content) => new()
    {
        ["Computer"] = _identity.Computer,
        ["UserId"] = _identity.UserId,
        ["UserName"] = _identity.UserName,
        ["LastUsed"] = DateTimeOffset.UtcNow,
        [_contentName] = content,
    };

    /// <summary>The content of a profile, or null if it has none.</summary>
    public JsonNode? ContentOf(JsonObject profile) => profile[_contentName];

    /// <summary>True when a profile belongs to this computer and user.</summary>
    public bool IsOwn(JsonObject profile) => _identity.Matches(Text(profile, "Computer"), Text(profile, "UserId"));

    /// <summary>The profiles with this computer's replaced by <paramref name="own"/>, in the same place, or added at the end.</summary>
    public List<JsonObject> ReplaceOwn(List<JsonObject> profiles, JsonObject own)
    {
        List<JsonObject> result = [.. profiles.Where(profile => !IsOwn(profile))];
        int index = profiles.FindIndex(IsOwn);
        result.Insert(index < 0 ? result.Count : Math.Min(index, result.Count), own);
        return result;
    }

    /// <summary>A text property of a profile, e.g. "Computer".</summary>
    public static string? Text(JsonObject profile, string name) =>
        profile[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    /// <summary>When a profile was last saved, if known.</summary>
    public static DateTimeOffset? LastUsed(JsonObject profile) =>
        profile["LastUsed"] is JsonValue value && value.TryGetValue(out DateTimeOffset moment) ? moment : null;

    /// <summary>Creates the folder if missing and tells whether files can be written there.</summary>
    /// <returns>The folder's full path.</returns>
    public static string PrepareFolder(string folder, out bool writable)
    {
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // IsWritable reports the folder as read-only below.
        }

        string path = Path.GetFullPath(folder);
        writable = IsWritable(path);
        return path;
    }

    /// <summary>True when files can be written in <paramref name="directory"/>.</summary>
    /// <remarks>Probes with a real file, since permissions alone don't cover Controlled Folder Access or read-only media.</remarks>
    public static bool IsWritable(string directory)
    {
        string probePath = Path.Combine(directory, $".write-test-{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllText(probePath, string.Empty);
            File.Delete(probePath);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Copies the file to ".invalid", for a profile whose content can't be read, before it's overwritten.</summary>
    public void KeepCopyAsInvalid()
    {
        try
        {
            File.Copy(FilePath, InvalidCopyPath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    // Keeps a corrupt file as ".invalid" instead of overwriting it, so the user can recover it.
    private void SetAsideInvalidFile()
    {
        try
        {
            File.Move(FilePath, InvalidCopyPath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
