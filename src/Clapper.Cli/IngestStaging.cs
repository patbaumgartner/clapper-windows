using System.Text.Json;
using Clapper.Core.Domain;
using Clapper.Core.Logging;
using Clapper.Core.Storage;

namespace Clapper.Cli;

/// <summary>
/// Imports the staged events file (produced by the PowerShell shell hook) into the take's event log.
/// The staging file is in the same format: one JSON object per line. Events are merged into the
/// existing log and deduplicated against it: an incoming event is a duplicate when the same command
/// line appears at (nearly) the same absolute time — a 1-second grace window absorbs clock jitter,
/// while a command that legitimately runs twice at different times is kept.
///
/// Every incoming event passes through <see cref="SecretMasker"/> on its way to disk (via
/// <see cref="EventLogWriter"/>), so a staging file from any producer — not just the shell hook —
/// can never leak a secret into the log.
/// </summary>
public static class IngestStaging
{
    private const double DuplicateGraceSeconds = 1.0;

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "ingest <projectId>");

        var root = options.Value("root") ?? DefaultRoot();
        var store = new ProjectStore(root);

        var project = store.LoadProject(projectId) ?? throw new InvalidOperationException($"Project '{projectId}' not found.");
        var take = ResolveTake(store, project, options.Value("take"));

        var stagingPath = GetStagingPath();
        if (!File.Exists(stagingPath))
        {
            stdout.WriteLine($"No staging file found at {stagingPath}. Install the PowerShell hook and run some commands.");
            return 0;
        }

        var existing = store.LoadEvents(project.Id, take.Id).ToList();
        var incoming = ParseStagingFile(stagingPath, take);

        // Append-only: existing events are never rewritten, new ones are masked and appended.
        var writer = store.OpenEventLog(project.Id, take.Id);
        var added = 0;

        foreach (var ev in incoming)
        {
            if (existing.Any(e => IsDuplicate(e, ev)))
            {
                continue;
            }

            writer.Append(ev); // masks secrets, writes the canonical camelCase JSONL line
            existing.Add(ev);
            added++;
        }

        stdout.WriteLine($"Ingested {added} event(s) from {stagingPath} into {store.EventsPath(project.Id, take.Id)}.");
        return 0;
    }

    /// <summary>
    /// True when <paramref name="incoming"/> repeats <paramref name="existing"/>: same command line at
    /// the same absolute time (within the grace window). Events without absolute timestamps fall back
    /// to command equality, which is the best available signal.
    /// </summary>
    internal static bool IsDuplicate(EventRecord existing, EventRecord incoming)
    {
        if (existing.Command is null || incoming.Command is null
            || !string.Equals(existing.Command, incoming.Command, StringComparison.Ordinal))
        {
            return false;
        }

        if (existing.At is { } existingAt && incoming.At is { } incomingAt)
        {
            return Math.Abs((existingAt - incomingAt).TotalSeconds) <= DuplicateGraceSeconds;
        }

        return true;
    }

    private static string DefaultRoot()
    {
        var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        return string.IsNullOrEmpty(videos)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Clapper")
            : Path.Combine(videos, "Clapper");
    }

    private static string GetStagingPath()
    {
        var envDir = Environment.GetEnvironmentVariable("CLAPPER_STAGING_DIR");
        if (!string.IsNullOrEmpty(envDir))
        {
            return Path.Combine(envDir, "clapper-events.jsonl");
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
        {
            return Path.Combine(localAppData, "Clapper", "staging", "clapper-events.jsonl");
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".clapper", "staging", "clapper-events.jsonl");
    }

    private static TakeMeta ResolveTake(ProjectStore store, Project project, string? takeId)
    {
        var takes = store.ListTakes(project.Id);
        if (takeId is not null)
        {
            return takes.FirstOrDefault(t => string.Equals(t.Id, takeId, StringComparison.Ordinal))
                ?? throw new InvalidOperationException($"Take '{takeId}' not found in project '{project.Id}'.");
        }

        return takes.Count switch
        {
            1 => takes[0],
            0 => throw new InvalidOperationException($"Project '{project.Id}' has no takes."),
            _ => throw new InvalidOperationException($"Project has {takes.Count} takes: {string.Join(", ", takes.Select(t => t.Id))}. Pass --take <id>."),
        };
    }

    private static List<EventRecord> ParseStagingFile(string path, TakeMeta take)
    {
        var events = new List<EventRecord>();

        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;

                var at = root.GetProperty("at").GetString();
                if (!DateTimeOffset.TryParse(at, out var atParsed))
                {
                    continue;
                }

                var t = (atParsed - take.StartedAt).TotalSeconds;

                events.Add(new EventRecord
                {
                    T = Math.Max(0, Math.Round(t, 3)),
                    At = atParsed,
                    Kind = EventKind.Command,
                    Command = root.GetProperty("command").GetString(),
                    DurationMs = root.TryGetProperty("durationMs", out var duration) && duration.ValueKind == JsonValueKind.Number
                        ? duration.GetInt64()
                        : null,
                    ExitCode = root.TryGetProperty("exitCode", out var exit) && exit.ValueKind == JsonValueKind.Number
                        ? exit.GetInt32()
                        : null,
                });
            }
            catch (Exception ex)
            {
                // Ignore malformed lines but keep going.
                Console.Error.WriteLine($"Warning: could not parse '{(line.Length > 80 ? line[..80] + "…" : line)}': {ex.Message}");
            }
        }

        events.Sort((a, b) => a.T.CompareTo(b.T));
        return events;
    }
}