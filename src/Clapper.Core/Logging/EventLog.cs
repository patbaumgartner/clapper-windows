using System.Text;
using System.Text.Json;
using PatBaumgartner.Clapper.Core.Domain;

namespace PatBaumgartner.Clapper.Core.Logging;

/// <summary>
/// Appends event records to a take's events.jsonl file. Every free-text field passes through
/// <see cref="SecretMasker"/> first, so secrets never reach disk.
/// </summary>
public sealed class EventLogWriter
{
    private readonly string _path;
    private readonly object _gate = new();

    public EventLogWriter(string path)
    {
        _path = path;
        var directory = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    public string Path => _path;

    /// <summary>Appends one event. The command and text fields are secret-masked before writing.</summary>
    public void Append(EventRecord record)
    {
        var masked = SecretMasker.MaskEvent(record);
        var line = masked.ToJsonLine();
        lock (_gate)
        {
            // Shared append: the app, the CLI and an agent may log into the same take at once.
            using var stream = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            stream.Write(new UTF8Encoding(false).GetBytes(line + "\n"));
        }
    }

    /// <summary>Appends many events in order.</summary>
    public void AppendRange(IEnumerable<EventRecord> records)
    {
        foreach (var record in records)
        {
            Append(record);
        }
    }
}

/// <summary>Reads back an events.jsonl file, skipping blank and malformed lines.</summary>
public static class EventLogReader
{
    /// <summary>
    /// Reads every record in the file, ordered by time. The log is append-only and can be written by
    /// several producers (the app, the shell hook via ingest, agents), so append order is not
    /// guaranteed to be chronological — reading sorts by <see cref="EventRecord.T"/> instead.
    /// </summary>
    public static IReadOnlyList<EventRecord> ReadAll(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        var records = new List<EventRecord>();
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                if (EventRecord.FromJsonLine(line) is { } record)
                {
                    records.Add(record);
                }
            }
            catch (JsonException)
            {
                // A half-written line after a crash; the rest of the log is still good.
            }
        }

        return [.. records.OrderBy(r => r.T)]; // stable: equal times keep append order
    }
}
