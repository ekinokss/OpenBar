using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenBar.Core.Diagnostics;
using OpenBar.Core.Models;

namespace OpenBar.Core.Settings;

/// <summary>
/// Per-instance persistence for sessions hidden in OpenBar. WidBar gives every
/// placed widget instance its own DataDirectory, and the plugin cannot write
/// the host settings JSON outside the settings dialog, so flyout hide/restore
/// actions persist immediately to hidden-sessions.json there. The same list is
/// mirrored in OpenBarSettings so settings JSON round-trips and migrates it.
/// </summary>
public sealed class HiddenSessionStore
{
    public const int CurrentSchemaVersion = 1;
    public const string FileName = "hidden-sessions.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly object _sync = new();
    private readonly Action<string>? _log;
    private List<HiddenSession> _entries;

    public HiddenSessionStore(
        string? directory,
        Action<string>? log = null,
        IEnumerable<HiddenSession>? initial = null)
    {
        FilePath = string.IsNullOrWhiteSpace(directory)
            ? null
            : Path.Combine(directory, FileName);
        _log = log;
        _entries = HiddenSession.Normalize(initial);
    }

    /// <summary>Full path of the per-instance JSON file, or null for memory-only use.</summary>
    public string? FilePath { get; }

    /// <summary>True when the sidecar path exists on disk (valid or not).</summary>
    public bool HasPersistedFile => FilePath is not null && File.Exists(FilePath);

    public event EventHandler? Changed;

    /// <summary>
    /// Loads the persisted file. Returns true only when a valid file was read;
    /// a missing or malformed file leaves the store empty (never crashes the
    /// widget) so the caller can seed from settings JSON migration data.
    /// </summary>
    public bool Load()
    {
        var path = FilePath;
        if (path is null || !File.Exists(path))
        {
            return false;
        }

        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            var document = JsonSerializer.Deserialize<HiddenSessionsDocument>(json, JsonOptions);
            if (document is null)
            {
                return false;
            }

            var loaded = HiddenSession.Normalize(document.HiddenSessions);
            lock (_sync)
            {
                _entries = loaded;
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is JsonException
            or IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            _log?.Invoke("Hidden session store could not be read: "
                + DiagnosticsRedaction.SafeException(exception));
            return false;
        }
    }

    public IReadOnlyList<HiddenSession> Snapshot()
    {
        lock (_sync)
        {
            return _entries.ToList();
        }
    }

    public bool IsHidden(string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return false;
        }

        var id = sessionId.Trim();
        lock (_sync)
        {
            return _entries.Any(entry => string.Equals(entry.SessionId, id, StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// Adds or updates hidden records. Returns the number of records added or
    /// changed; no file write or event occurs when nothing changed.
    /// </summary>
    public int Hide(IEnumerable<HiddenSession> entries)
    {
        var normalized = HiddenSession.Normalize(entries);
        if (normalized.Count == 0)
        {
            return 0;
        }

        int changed;
        List<HiddenSession> updated;
        lock (_sync)
        {
            updated = _entries.ToList();
            var indexById = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var index = 0; index < updated.Count; index++)
            {
                indexById[updated[index].SessionId] = index;
            }

            changed = 0;
            foreach (var entry in normalized)
            {
                if (indexById.TryGetValue(entry.SessionId, out var existingIndex))
                {
                    if (updated[existingIndex] != entry)
                    {
                        updated[existingIndex] = entry;
                        changed++;
                    }
                }
                else
                {
                    indexById[entry.SessionId] = updated.Count;
                    updated.Add(entry);
                    changed++;
                }
            }

            if (changed == 0)
            {
                return 0;
            }

            _entries = updated;
            PersistLocked(updated);
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return changed;
    }

    public bool Remove(string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return false;
        }

        return RemoveMany(new[] { sessionId }) > 0;
    }

    /// <summary>Removes the given hidden session ids; returns how many were removed.</summary>
    public int RemoveMany(IEnumerable<string> sessionIds)
    {
        var ids = sessionIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .ToHashSet(StringComparer.Ordinal);
        if (ids.Count == 0)
        {
            return 0;
        }

        int removed;
        lock (_sync)
        {
            var updated = _entries.Where(entry => !ids.Contains(entry.SessionId)).ToList();
            removed = _entries.Count - updated.Count;
            if (removed == 0)
            {
                return 0;
            }

            _entries = updated;
            PersistLocked(updated);
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return removed;
    }

    /// <summary>Removes every hidden record; returns how many were removed.</summary>
    public int Clear()
    {
        int removed;
        lock (_sync)
        {
            removed = _entries.Count;
            if (removed == 0)
            {
                return 0;
            }

            _entries = new List<HiddenSession>();
            PersistLocked(_entries);
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return removed;
    }

    private void PersistLocked(List<HiddenSession> entries)
    {
        var path = FilePath;
        if (path is null)
        {
            return;
        }

        string? tempPath = null;
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            tempPath = path + ".tmp";
            var document = new HiddenSessionsDocument
            {
                SchemaVersion = CurrentSchemaVersion,
                HiddenSessions = entries.ToList(),
            };
            var json = JsonSerializer.Serialize(document, JsonOptions);
            File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, path, overwrite: true);
            tempPath = null;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            _log?.Invoke("Hidden session store could not be saved: "
                + DiagnosticsRedaction.SafeException(exception));
        }
        finally
        {
            if (tempPath is not null)
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch
                {
                }
            }
        }
    }

    private sealed class HiddenSessionsDocument
    {
        public int SchemaVersion { get; set; } = CurrentSchemaVersion;

        public List<HiddenSession>? HiddenSessions { get; set; }
    }
}
