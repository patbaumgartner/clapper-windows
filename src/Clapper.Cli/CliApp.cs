using System.Globalization;
using System.Text;
using Clapper.Core.Domain;
using Clapper.Core.Editing;
using Clapper.Core.Export;
using Clapper.Core.Runtime;
using Clapper.Core.Stats;
using Clapper.Core.Storage;
using Clapper.Core.Transcription;
using Clapper.Mcp;

namespace Clapper.Cli;

/// <summary>
/// The clapper command line. Every command is a thin wrapper around Clapper.Core, so what
/// works here works identically in the desktop app and over MCP.
/// </summary>
public static class CliApp
{
    public const string Version = "0.1.0";

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintHelp(stdout);
            return args.Length == 0 ? 1 : 0;
        }

        if (args[0] is "-v" or "--version" or "version")
        {
            stdout.WriteLine($"clapper {Version}");
            return 0;
        }

        try
        {
            return args[0] switch
            {
                "new" => New(args[1..], stdout),
                "list" => List(args[1..], stdout),
                "info" => Info(args[1..], stdout),
                "demo" => Demo(args[1..], stdout, stderr),
                "rough-cut" => RoughCut(args[1..], stdout, stderr),
                "export" => Export(args[1..], stdout, stderr),
                "transcribe" => Transcribe(args[1..], stdout, stderr),
                "ingest" => Ingest(args[1..], stdout, stderr),
                "log" => Log(args[1..], stdout, stderr),
                "mcp" => Mcp(args[1..], stdout),
                _ => Unknown(args[0], stderr),
            };
        }
        catch (Exception ex)
        {
            stderr.WriteLine($"error: {ex.Message}");
            return 1;
        }
    }

    // ---------------------------------------------------------------- commands

    private static int New(string[] args, TextWriter stdout)
    {
        var options = Options.Parse(args);
        var name = options.Positional.Count > 0 ? options.Positional[0] : "Untitled project";
        var store = StoreFor(options);

        var project = store.CreateProject(name);
        stdout.WriteLine($"Created project {project.Id}");
        stdout.WriteLine($"Location: {store.ProjectDirectory(project.Id)}");
        return 0;
    }

    private static int List(string[] args, TextWriter stdout)
    {
        var options = Options.Parse(args);
        var store = StoreFor(options);

        var projects = store.ListProjects();
        if (projects.Count == 0)
        {
            stdout.WriteLine($"No projects in {store.RootDirectory}. Create one with: clapper new <name>");
            return 0;
        }

        stdout.WriteLine($"{"ID",-46} {"Takes",6}  Name");
        foreach (var project in projects)
        {
            stdout.WriteLine($"{project.Id,-46} {project.TakeCount,6}  {project.Name}");
        }

        return 0;
    }

    private static int Info(string[] args, TextWriter stdout)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "info <projectId>");
        var store = StoreFor(options);

        var project = store.LoadProject(projectId) ?? throw new InvalidOperationException($"Project '{projectId}' not found.");
        var takes = store.ListTakes(project.Id);
        var stats = ProjectStats.Compute(takes, store.ListProposals(project.Id));

        stdout.WriteLine($"Project: {project.Name} ({project.Id})");
        stdout.WriteLine($"Created: {project.CreatedAt:yyyy-MM-dd HH:mm}");
        stdout.WriteLine($"Takes:   {stats.TakeCount}");
        stdout.WriteLine($"Recorded: {FormatDuration(stats.RecordedSeconds)}");
        stdout.WriteLine($"Proposals waiting: {stats.ProposedCount}   Accepted: {stats.AcceptedCount}   Rejected: {stats.RejectedCount}");
        stdout.WriteLine($"Estimated saved by accepted edits: {FormatDuration(stats.EstimatedSavedSeconds)}");
        stdout.WriteLine();
        foreach (var take in takes)
        {
            var video = string.IsNullOrEmpty(take.VideoFile) ? "no video" : take.VideoFile;
            stdout.WriteLine($"  {take.Id}  {take.Title}  {FormatDuration(take.DurationSeconds)}  {take.Status}  {video}");
        }

        return 0;
    }

    private static int Demo(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var options = Options.Parse(args);
        var store = StoreFor(options);

        var ffmpeg = options.Value("ffmpeg") ?? "ffmpeg";
        var ffprobe = options.Value("ffprobe") ?? "ffprobe";
        var runner = new ProcessRunner();

        // Is ffmpeg available? The demo needs it to synthesize a video and render the export.
        var probe = runner.Run(ffmpeg, ["-version"], timeout: TimeSpan.FromSeconds(30));
        if (!probe.Success)
        {
            stderr.WriteLine("The demo needs ffmpeg on PATH (or pass --ffmpeg). See https://ffmpeg.org/download.html");
            return 1;
        }

        var exporter = new FfmpegExporter(runner, ffmpeg, ffprobe);
        var result = DemoProject.Create(store, exporter, runner, stdout);

        stdout.WriteLine();
        stdout.WriteLine($"Open the project:            {store.ProjectDirectory(result.ProjectId)}");
        stdout.WriteLine($"Watch the rough-cut export:  {result.ExportPath}");
        stdout.WriteLine($"Try the agent workflow:      clapper mcp   (then ask your agent to list_projects)");
        return 0;
    }

    private static int RoughCut(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "rough-cut <projectId>");
        var store = StoreFor(options);

        var project = store.LoadProject(projectId) ?? throw new InvalidOperationException($"Project '{projectId}' not found.");
        var take = ResolveTake(store, project, options.Value("take"));

        var transcript = store.LoadTranscript(project.Id, take.Id)
            ?? throw new InvalidOperationException($"Take '{take.Id}' has no transcript. Run: clapper transcribe {project.Id} --take {take.Id}");
        var events = store.LoadEvents(project.Id, take.Id);

        var proposals = RoughCutEngine.Propose(take.Id, transcript, events, take.DurationSeconds);
        store.ReplaceProposals(project.Id, take.Id, proposals);

        var autoApprove = options.Has("auto-approve");
        if (autoApprove)
        {
            foreach (var proposal in proposals)
            {
                store.SetProposalStatus(project.Id, proposal.Id, EditStatus.Accepted);
            }
        }

        var saved = proposals.Where(p => p.Kind == EditKind.Cut).Sum(p => p.End - p.Start);
        stdout.WriteLine($"Rough cut found {proposals.Count} proposal(s), saving about {saved:0.0}s of source time.");
        foreach (var proposal in proposals)
        {
            stdout.WriteLine($"  {proposal.Id}  {proposal.Kind,-8} {proposal.Start,7:0.0}s–{proposal.End,7:0.0}s  {proposal.Reason}");
        }

        stdout.WriteLine(autoApprove
            ? "All proposals accepted (--auto-approve)."
            : "Review them in the Clapper app, or accept individually: clapper ... (or ask your agent).");
        return 0;
    }

    private static int Export(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "export <projectId>");
        var store = StoreFor(options);

        var project = store.LoadProject(projectId) ?? throw new InvalidOperationException($"Project '{projectId}' not found.");
        var take = ResolveTake(store, project, options.Value("take"));

        if (string.IsNullOrEmpty(take.VideoFile))
        {
            throw new InvalidOperationException($"Take '{take.Id}' has no recorded video file.");
        }

        var videoPath = Path.IsPathRooted(take.VideoFile)
            ? take.VideoFile
            : Path.Combine(store.TakeDirectory(project.Id, take.Id), take.VideoFile);
        if (!File.Exists(videoPath))
        {
            throw new InvalidOperationException($"Video file not found: {videoPath}");
        }

        var profile = ExportProfile.FromId(options.Value("profile") ?? "youtube");
        var runner = new ProcessRunner();
        var exporter = new FfmpegExporter(runner, options.Value("ffmpeg"), options.Value("ffprobe"));

        var source = exporter.Probe(videoPath);
        var plan = TimelineCompiler.Compile(take.Id, take.DurationSeconds, store.LoadPlan(project.Id));
        if (plan.Count == 0)
        {
            plan = [new RenderSegment(take.Id, 0, source.DurationSeconds ?? take.DurationSeconds, 1.0, null, null)];
        }

        var outputPath = options.Value("out")
            ?? Path.Combine(store.ExportsDirectory(project.Id), $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{profile.Id}.mp4");

        stdout.WriteLine($"Exporting {plan.Count} segment(s) as {profile.DisplayName}...");
        var result = exporter.Export(videoPath, plan, profile, outputPath, source);
        if (!result.Success)
        {
            stderr.WriteLine($"ffmpeg failed (exit {result.ExitCode}):");
            stderr.WriteLine(result.StdErr);
            return 1;
        }

        take.Status = TakeStatus.Exported;
        store.SaveTake(project.Id, take);
        stdout.WriteLine($"Exported: {outputPath}");
        return 0;
    }

    private static int Transcribe(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "transcribe <projectId>");
        var store = StoreFor(options);

        var project = store.LoadProject(projectId) ?? throw new InvalidOperationException($"Project '{projectId}' not found.");
        var take = ResolveTake(store, project, options.Value("take"));

        if (string.IsNullOrEmpty(take.VideoFile))
        {
            throw new InvalidOperationException($"Take '{take.Id}' has no recorded video file to transcribe.");
        }

        var videoPath = Path.IsPathRooted(take.VideoFile)
            ? take.VideoFile
            : Path.Combine(store.TakeDirectory(project.Id, take.Id), take.VideoFile);

        var whisper = options.Value("whisper") ?? FindWhisper();
        if (whisper is null)
        {
            stderr.WriteLine("No whisper found. Install whisper.cpp (https://github.com/ggerganov/whisper.cpp),");
            stderr.WriteLine("put whisper-cli on PATH, or pass --whisper /path/to/whisper-cli.");
            stderr.WriteLine("Clapper transcribes locally: your audio never leaves your machine.");
            return 1;
        }

        var audioPath = Path.Combine(Path.GetTempPath(), $"clapper-audio-{take.Id}.wav");
        var runner = new ProcessRunner();

        // Extract audio first: whisper works best with 16 kHz mono wav.
        var extract = runner.Run(options.Value("ffmpeg") ?? "ffmpeg",
            ["-y", "-i", videoPath, "-vn", "-ac", "1", "-ar", "16000", audioPath],
            timeout: TimeSpan.FromMinutes(30));
        if (!extract.Success)
        {
            stderr.WriteLine($"Could not extract audio: {extract.StdErr}");
            return 1;
        }

        var model = options.Value("model") ?? "ggml-base";
        var modelPath = ResolveWhisperModel(model, options.Value("model-path"));

        var run = runner.Run(whisper,
            ["-m", modelPath, "-f", audioPath, "-oj", "-of", Path.Combine(Path.GetTempPath(), $"clapper-whisper-{take.Id}")],
            timeout: TimeSpan.FromHours(2));
        if (!run.Success)
        {
            stderr.WriteLine($"whisper failed (exit {run.ExitCode}): {run.StdErr}");
            return 1;
        }

        var jsonPath = Path.Combine(Path.GetTempPath(), $"clapper-whisper-{take.Id}.json");
        if (!File.Exists(jsonPath))
        {
            stderr.WriteLine($"whisper produced no JSON at {jsonPath}");
            return 1;
        }

        var language = options.Value("language") ?? "en";
        var transcript = WhisperTranscriptParser.Parse(File.ReadAllText(jsonPath), language);
        store.SaveTranscript(project.Id, take.Id, transcript);

        take.Status = TakeStatus.Transcribed;
        store.SaveTake(project.Id, take);

        stdout.WriteLine($"Transcribed {transcript.Words.Count} words ({transcript.Segments.Count} segments) with whisper '{model}'.");
        stdout.WriteLine($"Saved: {store.TranscriptPath(project.Id, take.Id)}");
        return 0;
    }

    private static int Ingest(string[] args, TextWriter stdout, TextWriter stderr) =>
        IngestStaging.Run(args, stdout, stderr);

    private static int Log(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "log <projectId>");
        var store = StoreFor(options);

        var project = store.LoadProject(projectId) ?? throw new InvalidOperationException($"Project '{projectId}' not found.");
        var take = ResolveTake(store, project, options.Value("take"));

        var kindText = options.Value("kind") ?? "note";
        if (!Enum.TryParse<EventKind>(kindText, ignoreCase: true, out var kind))
        {
            throw new InvalidOperationException($"Unknown event kind '{kindText}'. Use command, focus, typing, click, marker or note.");
        }

        var record = new EventRecord
        {
            T = options.Value("time") is { } timeText
                ? double.Parse(timeText, CultureInfo.InvariantCulture)
                : DateTimeOffset.UtcNow.Subtract(take.StartedAt).TotalSeconds,
            Kind = kind,
            Command = options.Value("command"),
            ExitCode = options.Value("exit") is { } exitText ? int.Parse(exitText, CultureInfo.InvariantCulture) : null,
            DurationMs = options.Value("duration-ms") is { } durationText ? long.Parse(durationText, CultureInfo.InvariantCulture) : null,
            App = options.Value("app"),
            WindowTitle = options.Value("window"),
            File = options.Value("file"),
            Line = options.Value("line") is { } lineText ? int.Parse(lineText, CultureInfo.InvariantCulture) : null,
            CharCount = options.Value("chars") is { } charsText ? int.Parse(charsText, CultureInfo.InvariantCulture) : null,
            Label = options.Value("label"),
            Text = options.Value("text"),
        };

        store.OpenEventLog(project.Id, take.Id).Append(record);
        stdout.WriteLine($"Logged {kind} event at {record.T:0.0}s. Secrets in command/text are masked automatically.");
        return 0;
    }

    private static int Mcp(string[] args, TextWriter stdout)
    {
        var options = Options.Parse(args);
        var store = StoreFor(options);
        var server = new McpServer(store, new FfmpegExporter(new ProcessRunner(), options.Value("ffmpeg")));

        Console.Error.WriteLine($"clapper MCP server on stdio (protocol {McpServer.LatestProtocolVersion}). Press Ctrl+C to stop.");
        server.RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput()).GetAwaiter().GetResult();
        return 0;
    }

    // ---------------------------------------------------------------- helpers

    private static ProjectStore StoreFor(Options options) =>
        new(options.Value("root") ?? DefaultRoot());

    /// <summary>Projects live in the user's Videos folder by default: recordings belong there.</summary>
    internal static string DefaultRoot()
    {
        var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        return string.IsNullOrEmpty(videos)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Clapper")
            : Path.Combine(videos, "Clapper");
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

    private static string? FindWhisper()
    {
        foreach (var name in new[] { "whisper-cli", "whisper", "main" })
        {
            var path = SearchPath(name);
            if (path is not null)
            {
                return path;
            }
        }

        return null;
    }

    private static string? SearchPath(string name)
    {
        var executable = OperatingSystem.IsWindows() ? name + ".exe" : name;
        var paths = Environment.GetEnvironmentVariable("PATH")?.Split(Path.PathSeparator) ?? [];
        foreach (var directory in paths)
        {
            try
            {
                var candidate = Path.Combine(directory, executable);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (ArgumentException)
            {
                // Malformed PATH entry; skip.
            }
        }

        return null;
    }

    private static string ResolveWhisperModel(string model, string? modelPath)
    {
        if (modelPath is not null)
        {
            return modelPath;
        }

        // Common locations for whisper.cpp models.
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var candidate in new[]
        {
            Path.Combine(home, ".clapper", "models", model + ".bin"),
            Path.Combine(home, "whisper.cpp", "models", model + ".bin"),
            Path.Combine(AppContext.BaseDirectory, "models", model + ".bin"),
        })
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException(
            $"Whisper model '{model}.bin' not found. Download it (for example ggml-base.bin from huggingface.co/ggerganov/whisper.cpp) " +
            $"into ~/.clapper/models, or pass --model-path /path/to/model.bin");
    }

    private static string FormatDuration(double seconds)
    {
        var time = TimeSpan.FromSeconds(seconds);
        return time.TotalHours >= 1 ? $"{(int)time.TotalHours}h {time.Minutes}m" : $"{time.Minutes}m {time.Seconds}s";
    }

    private static int Unknown(string command, TextWriter stderr)
    {
        stderr.WriteLine($"Unknown command '{command}'.");
        PrintHelp(stderr);
        return 1;
    }

    private static void PrintHelp(TextWriter writer) =>
        writer.WriteLine($"""
            clapper {Version} — the open-source recorder that knows what you did (Windows)

            Usage: clapper <command> [options]

            Commands:
              new <name>                              Create a project
              list                                    List projects
              info <projectId>                        Project stats and takes
              demo                                    Generate a demo project, rough-cut it and export (needs ffmpeg)
              rough-cut <projectId> [--take <id>]     Run the automatic first pass; creates reviewable proposals
              export <projectId> [--take <id>]        Render the accepted plan [--profile youtube|shorts|linkedin|x] [--out <file>]
              transcribe <projectId> --take <id>      Local transcription with whisper.cpp [--model ggml-base] [--language en]
              ingest <projectId> --take <id>          Fold the shell hook staging file into the event log
              log <projectId> --take <id>             Append an event to the log [--kind command] [--command "..."] [--exit 0]
              mcp                                     Run the MCP server on stdio for Claude Code, Codex, Cursor, ...

            Options:
              --root <dir>                            Project store root (default: ~/Videos/Clapper)
              -h, --help                              Show help
              -v, --version                           Show version

            Everything stays on your machine. Nothing is uploaded, ever.
            """);
}
