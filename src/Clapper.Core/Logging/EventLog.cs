using System.Text;
using Clapper.Core.Domain;

namespace Clapper.Core.Logging;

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
            File.AppendAllText(_path, line + Environment.NewLine, new System.Text.UTF8Encoding(false));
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

            var record = EventRecord.FromJsonLine(line);
            if (record is not null)
            {
                records.Add(record);
            }
        }

        records.Sort((a, b) => a.T.CompareTo(b.T)); // stable: equal times keep append order
        return records;
    }
}
