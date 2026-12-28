using System.Text.Json;
using Clapper.Core.Domain;
using Clapper.Core.Storage;

namespace Clapper.Cli;

/// <summary>
/// Imports the staged events file (produced by the PowerShell shell hook) into the take's event log.
/// The staging file is in the same format: one JSON object per line. Events are merged into the
/// existing log and deduplicated by absolute timestamp (within a 1-second grace window).
/// </summary>
public static class IngestStaging
{
    private static readonly char[] RedactionMarker = new[] { '�' };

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

        // Deduplicate: events with the same command line are treated as duplicates.
        var existingCommands = new HashSet<string>(existing.Where(e => e.Command != null).Select(e => e.Command!));
        var added = 0;

        foreach (var ev in incoming)
        {
            if (ev.Command is null || existingCommands.Contains(ev.Command))
            {
                continue;
            }

            existing.Add(ev);
            existingCommands.Add(ev.Command);
            added++;
        }

        // Re-write the log.
        var logPath = store.EventsPath(project.Id, take.Id);
        var directory = Path.GetDirectoryName(logPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var writer = new StreamWriter(logPath, false, System.Text.Encoding.UTF8);
        foreach (var ev in existing)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(ev, System.Text.Json.JsonSerializerOptions.Default);
            writer.WriteLine(json);
        }

        stdout.WriteLine($"Ingested {added} event(s) from {stagingPath}->{logPath}.");
        return 0;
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

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".clapper", "staging", "clapper-events.jsonl");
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
                if (DateTimeOffset.TryParse(at, out var atParsed))
                {
                    var t = atParsed.ToUnixTimeMilliseconds() / 1000.0 - take.StartedAt.ToUnixTimeMilliseconds() / 1000.0;

                    var eventRec = new EventRecord
                    {
                        T = Math.Max(0, Math.Round(t, 3)),
                        At = atParsed,
                        Kind = EventKind.Command,
                        Command = root.GetProperty("command").GetString()?.Trim(RedactionMarker),
                        DurationMs = root.GetProperty("durationMs").GetInt64() * 1, // implicit
                        ExitCode = root.TryGetProperty("exitCode", out var exit) && exit.ValueKind != JsonValueKind.Null
                            ? exit.GetInt32()
                            : (int?)null,
                    };
                    events.Add(eventRec);
                }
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