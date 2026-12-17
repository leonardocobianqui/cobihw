using System.IO;
using System.Text.Json.Nodes;
using CobiHw.Presentation.Settings;

namespace CobiHw.Presentation.History;

/// <summary>
/// Reads and writes cobihw.history.json next to the settings, with one profile per computer and user, like the settings:
/// a portable copy taken to another PC keeps each PC's history apart.
/// </summary>
/// <remarks>
/// A file that can't be read at start (another process holds it) is read again on the next save and added to what
/// was recorded meanwhile, so a busy file never makes the app overwrite the saved history.
/// </remarks>
public sealed class HistoryStore
{
    private const string FileName = "cobihw.history.json";
    private const int FormatVersion = 1;

    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(250);

    private readonly ProfileFile _file;
    private readonly bool _writable;
    // False until the file was read; until then the history in memory holds only what this run recorded.
    private bool _loaded;
    // Last saved content, to skip writes when nothing changed.
    private byte[]? _lastWritten;

    private HistoryStore(string filePath, ProfileIdentity identity, bool writable)
    {
        _file = new ProfileFile(filePath, identity, FormatVersion, "History");
        _writable = writable;
    }

    /// <summary>Full path of the history file.</summary>
    public string FilePath => _file.FilePath;

    /// <summary>Store in the same folder as the settings, for the same computer and user.</summary>
    /// <remarks>
    /// Settings written by a newer version mean that version runs from this folder, so the history isn't written either:
    /// that version may keep the two files in step in a way this one doesn't know.
    /// </remarks>
    public static HistoryStore BesideSettings(SettingsStore settings) =>
        new(Path.Combine(Path.GetDirectoryName(settings.FilePath)!, FileName), settings.Identity, settings.FolderWritable && settings.Access != SettingsAccess.NewerFormat);

    /// <summary>Loads this profile's history.</summary>
    /// <returns>Empty when there's no file yet or another process holds it; in that case the next save reads it again.</returns>
    public NetworkHistory Load()
    {
        if (_file.Load() is not List<JsonObject> profiles)
        {
            return new NetworkHistory();
        }

        _loaded = true;
        NetworkHistory history = OwnHistory(profiles, out bool repaired);
        // A repaired history differs from the file, so the next save has to write it even if nothing else changes.
        _lastWritten = repaired ? null : HistoryJson.ToBytes(history);
        return history;
    }

    /// <summary>Saves this profile's history, keeping the other profiles in the file.</summary>
    /// <param name="history">The history in memory. If the file couldn't be read before, what it holds is added to this first.</param>
    /// <returns>False when the folder is read-only or the file is busy; nothing is lost, the next save tries again.</returns>
    public bool Save(NetworkHistory history)
    {
        if (!_writable)
        {
            return false;
        }

        if (!_loaded)
        {
            if (_file.Load() is not List<JsonObject> profiles)
            {
                return false;
            }

            history.Merge(OwnHistory(profiles, out _));
            _loaded = true;
        }

        byte[] content = HistoryJson.ToBytes(history);

        if (_lastWritten is not null && content.AsSpan().SequenceEqual(_lastWritten))
        {
            return true;
        }

        if (!_file.Rewrite(profiles => _file.ReplaceOwn(profiles, _file.Own(HistoryJson.ToNode(history)))))
        {
            return false;
        }

        _lastWritten = content;
        return true;
    }

    /// <summary>Saves, retrying while the file is busy (used on exit).</summary>
    public bool Save(NetworkHistory history, TimeSpan patience)
    {
        long deadline = Environment.TickCount64 + (long)patience.TotalMilliseconds;

        while (!Save(history))
        {
            if (!_writable || Environment.TickCount64 >= deadline)
            {
                return false;
            }

            Thread.Sleep(RetryDelay);
        }

        return true;
    }

    /// <summary>Empties the history and saves it empty; whatever the file held for this profile is discarded.</summary>
    /// <returns>False when it couldn't be written now; the next save writes it empty.</returns>
    public bool Clear(NetworkHistory history)
    {
        history.Clear();
        _loaded = true;
        return Save(history);
    }

    // What can't be read is dropped item by item, after the file is copied to .invalid, so the next save doesn't
    // silently lose it. A newer version's file is never written, so there's nothing to copy.
    private NetworkHistory OwnHistory(List<JsonObject> profiles, out bool repaired)
    {
        repaired = false;

        if (profiles.FirstOrDefault(_file.IsOwn) is not JsonObject own)
        {
            return new NetworkHistory();
        }

        NetworkHistory history = HistoryJson.FromNode(_file.ContentOf(own), out repaired);

        if (repaired && !_file.IsNewerFormat)
        {
            _file.KeepCopyAsInvalid();
        }

        return history;
    }
}
