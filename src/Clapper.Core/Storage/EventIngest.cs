using System.Text;
using System.Text.Json;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Logging;

namespace PatBaumgartner.Clapper.Core.Storage;

/// <summary>What an ingest run did.</summary>
/// <param name="Added">Events that were new and are in the take's log now.</param>
/// <param name="OutsideTake">Events left alone because they happened before or after the take.</param>
/// <param name="Unreadable">Lines that were not a valid event.</param>
public sealed record IngestResult(int Added, int OutsideTake, int Unreadable);

/// <summary>
/// Brings the events that shell hooks and the editor extension collected into a take's event log.
/// They write with wall-clock times and know nothing about takes; the take's start and length decide
/// what belongs to it. Running it twice adds nothing twice.
/// </summary>
public static class EventIngest
{
    private const double DuplicateGraceSeconds = 1.0;
    private static readonly TimeSpan KeepStagedFor = TimeSpan.FromDays(14);

    public static IngestResult Run(ProjectStore store, string projectId, TakeMeta take, string? stagingPath = null)
    {
        stagingPath ??= ProjectStore.StagingFilePath;
        if (!File.Exists(stagingPath))
        {
            return new IngestResult(0, 0, 0);
        }

        var (staged, unreadable) = Read(stagingPath);
        var known = store.LoadEvents(projectId, take.Id).ToList();
        var log = store.OpenEventLog(projectId, take.Id);
        var added = 0;
        var outside = 0;

        foreach (var record in staged.OrderBy(e => e.At))
        {
            if (PlaceInTake(record, take) is not { } placed)
            {
                outside++;
                continue;
            }

            var masked = SecretMasker.MaskEvent(placed); // the log holds masked text, so compare masked text
            if (known.Any(e => IsDuplicate(e, masked)))
            {
                continue;
            }

            log.Append(masked);
            known.Add(masked);
            added++;
        }

        ForgetOldEvents(stagingPath, staged);
        return new IngestResult(added, outside, unreadable);
    }

    /// <summary>
    /// The event in take time, or null when it is not part of the take. A command that was already
    /// running when the recording started counts from the first frame.
    /// </summary>
    internal static EventRecord? PlaceInTake(EventRecord record, TakeMeta take)
    {
        var start = (record.At!.Value - take.StartedAt).TotalSeconds;
        var end = start + (record.DurationMs ?? 0) / 1000.0;
        if (end < 0 || (take.DurationSeconds > 0 && start > take.DurationSeconds))
        {
            return null;
        }

        return start >= 0
            ? record with { T = Math.Round(start, 3) }
            : record with { T = 0, DurationMs = (long)Math.Round(end * 1000) };
    }

    /// <summary>The same thing at the same moment. Real repetitions happen at another time and are kept.</summary>
    internal static bool IsDuplicate(EventRecord existing, EventRecord incoming)
    {
        if (existing.Kind != incoming.Kind
            || existing.Command != incoming.Command
            || existing.File != incoming.File
            || existing.Line != incoming.Line
            || existing.Label != incoming.Label
            || existing.Text != incoming.Text)
        {
            return false;
        }

        return existing.At is { } existingAt && incoming.At is { } incomingAt
            ? Math.Abs((existingAt - incomingAt).TotalSeconds) <= DuplicateGraceSeconds
            : Math.Abs(existing.T - incoming.T) <= DuplicateGraceSeconds;
    }

    private static (List<EventRecord> Events, int Unreadable) Read(string path)
    {
        var events = new List<EventRecord>();
        var unreadable = 0;

        // Shells keep appending while this reads.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (Parse(line) is { } record)
            {
                events.Add(record);
            }
            else
            {
                unreadable++;
            }
        }

        return (events, unreadable);
    }

    private static EventRecord? Parse(string line)
    {
        try
        {
            var record = JsonSerializer.Deserialize<EventRecord>(line, ClapperJson.LineOptions);
            return record?.At is null ? null : record;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The staging file is a list of everything you ran; it should not become a permanent one.</summary>
    private static void ForgetOldEvents(string path, List<EventRecord> staged)
    {
        var cutoff = DateTimeOffset.UtcNow - KeepStagedFor;
        if (!staged.Any(e => e.At < cutoff))
        {
            return;
        }

        try
        {
            var recent = staged.Where(e => e.At >= cutoff).Select(e => e.ToJsonLine() + "\n");
            File.WriteAllText(path, string.Concat(recent), new UTF8Encoding(false));
        }
        catch (IOException)
        {
            // A shell is writing right now; the next ingest cleans up.
        }
    }
}
