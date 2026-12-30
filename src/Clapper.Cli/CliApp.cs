using System.Globalization;
using Clapper.Core.Domain;
using Clapper.Core.Editing;
using Clapper.Core.Export;
using Clapper.Core.Recording;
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
    public const string Version = "0.2.0";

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
                "add" => Add(args[1..], stdout),
                "record" => Record(args[1..], stdout, stderr),
                "rough-cut" => RoughCut(args[1..], stdout, stderr),
                "proposals" => Proposals(args[1..], stdout),
                "accept" => Decide(args[1..], stdout, EditStatus.Accepted, "accept"),
                "reject" => Decide(args[1..], stdout, EditStatus.Rejected, "reject"),
                "undo" => Decide(args[1..], stdout, EditStatus.Proposed, "undo"),
                "events" => Events(args[1..], stdout),
                "frame" => Frame(args[1..], stdout, stderr),
                "chapters" => Chapters(args[1..], stdout),
                "brandkit" => BrandKit(args[1..], stdout),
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

    // ---------------------------------------------------------------- project commands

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

    // ---------------------------------------------------------------- recording and importing

    private static int Add(string[] args, TextWriter stdout)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "add <projectId>");
        var store = StoreFor(options);

        var project = store.LoadProject(projectId) ?? throw new InvalidOperationException($"Project '{projectId}' not found.");

        var videoSource = options.Value("video")
            ?? (options.Positional.Count > 1 ? options.Positional[1] : null)
            ?? throw new InvalidOperationException("Usage: clapper add <projectId> --video <path> [--title <t>] [--camera <path>]");
        if (!File.Exists(videoSource))
        {
            throw new InvalidOperationException($"Video file not found: {videoSource}");
        }

        var title = options.Value("title") ?? Path.GetFileNameWithoutExtension(videoSource);
        var take = store.CreateTake(project.Id, title);
        var takeDirectory = store.TakeDirectory(project.Id, take.Id);

        // Copy, never move: the original file stays where it is.
        var videoPath = Path.Combine(takeDirectory, "video.mp4");
        File.Copy(videoSource, videoPath, overwrite: true);

        var exporter = new FfmpegExporter(new ProcessRunner(), options.Value("ffmpeg"), options.Value("ffprobe"));
        var source = exporter.Probe(videoPath);

        take.VideoFile = "video.mp4";
        take.DurationSeconds = source.DurationSeconds ?? 0;
        take.SourceWidth = source.Width;
        take.SourceHeight = source.Height;
        take.HasAudio = source.HasAudio;

        if (options.Value("camera") is { } cameraSource)
        {
            if (!File.Exists(cameraSource))
            {
                throw new InvalidOperationException($"Camera file not found: {cameraSource}");
            }

            File.Copy(cameraSource, Path.Combine(takeDirectory, "camera.mp4"), overwrite: true);
            take.CameraFile = "camera.mp4";
        }

        store.SaveTake(project.Id, take);

        stdout.WriteLine($"Added take {take.Id} to '{project.Name}': {take.DurationSeconds:0.0}s at {source.Width}x{source.Height} ({(source.HasAudio ? "with audio" : "no audio")}).");
        stdout.WriteLine($"Next: clapper rough-cut {project.Id} --take {take.Id}");
        return 0;
    }

    private static int Record(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "record <projectId>");
        var store = StoreFor(options);

        var ffmpeg = options.Value("ffmpeg") ?? "ffmpeg";
        var runner = new ProcessRunner();
        var service = new RecordingService(
            store,
            new ScreenRecorder(runner, ffmpeg),
            new FfmpegExporter(runner, ffmpeg, options.Value("ffprobe") ?? "ffprobe"));

        var testPattern = options.Has("test-pattern");
        var spec = new RecordingSpec
        {
            RecordScreen = !options.Has("no-screen"),
            WindowTitle = options.Value("window"),
            TestPattern = testPattern,
            RecordMic = options.Has("mic"),
            MicDevice = options.Value("mic-device"),
            RecordCamera = options.Has("camera"),
            CameraDevice = options.Value("camera-device"),
            SegmentSeconds = options.Value("segment-seconds") is { } segmentText
                ? int.Parse(segmentText, CultureInfo.InvariantCulture)
                : 900,
            MaxDurationSeconds = options.Value("duration") is { } durationText
                ? double.Parse(durationText, CultureInfo.InvariantCulture)
                : null,
        };

        var title = options.Value("title") ?? $"Take {DateTimeOffset.Now:yyyy-MM-dd HH:mm}";

        stdout.WriteLine($"Sources: {(spec.TestPattern ? "test pattern" : spec.WindowTitle is { } window ? $"window \"{window}\"" : "screen")}" +
            (spec.RecordMic ? " + mic" : string.Empty) + (spec.RecordCamera ? " + camera" : string.Empty));

        string takeId;
        try
        {
            takeId = service.Start(spec, projectId, title);
        }
        catch (InvalidOperationException ex)
        {
            stderr.WriteLine(ex.Message);
            return 1;
        }

        stdout.WriteLine($"Recording take {takeId} — press Ctrl+C to stop" +
            (spec.MaxDurationSeconds is { } max ? $" (or it stops by itself after {max:0.#}s)" : string.Empty) + ".");

        ConsoleCancelEventHandler? cancelHandler = null;
        try
        {
            cancelHandler = (_, e) =>
            {
                e.Cancel = true; // let our own shutdown path run
                service.Stop();
            };
            Console.CancelKeyPress += cancelHandler;

            service.WaitForCompletion();
            service.Stop(); // no-op when ffmpeg already exited on its own (-t)
        }
        finally
        {
            if (cancelHandler is not null)
            {
                Console.CancelKeyPress -= cancelHandler;
            }
        }

        var outcome = service.Finish(projectId, takeId);
        if (!outcome.Success)
        {
            stderr.WriteLine($"Recording failed: {outcome.Error}");
            return 1;
        }

        stdout.WriteLine($"Recorded {outcome.DurationSeconds:0.0}s at {outcome.Width}x{outcome.Height} ({(outcome.HasAudio ? "with audio" : "no audio")}).");
        stdout.WriteLine($"Take: {outcome.TakeId}");
        stdout.WriteLine($"Video: {outcome.VideoPath}");
        if (outcome.CameraPath is not null)
        {
            stdout.WriteLine($"Camera: {outcome.CameraPath}");
        }

        stdout.WriteLine($"Next: clapper transcribe {projectId} --take {takeId}, then clapper rough-cut {projectId}");
        return 0;
    }

    // ---------------------------------------------------------------- demo and editing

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

        // A transcript is optional: without one, the engine still proposes from the event log
        // (chapter markers, flagged retakes, build speed-ups). Transcribe for the full pass.
        var transcript = store.LoadTranscript(project.Id, take.Id) ?? new Transcript();
        var hasTranscript = store.LoadTranscript(project.Id, take.Id) is not null;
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

        if (!hasTranscript)
        {
            stdout.WriteLine("Note: no transcript yet — only event-based proposals were possible. Run 'clapper transcribe' for filler, pause and restart detection.");
        }

        stdout.WriteLine(autoApprove
            ? "All proposals accepted (--auto-approve)."
            : $"Review them: clapper proposals {project.Id}  →  clapper accept {project.Id} <id>  (or ask your agent).");
        return 0;
    }

    // ---------------------------------------------------------------- review workflow

    private static int Proposals(string[] args, TextWriter stdout)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "proposals <projectId>");
        var store = StoreFor(options);

        var project = store.LoadProject(projectId) ?? throw new InvalidOperationException($"Project '{projectId}' not found.");

        EditStatus? status = null;
        if (options.Value("status") is { } statusText)
        {
            if (!Enum.TryParse<EditStatus>(statusText, ignoreCase: true, out var parsed))
            {
                throw new InvalidOperationException($"Unknown status '{statusText}'. Use proposed, accepted or rejected.");
            }

            status = parsed;
        }

        var proposals = store.ListProposals(project.Id, status);
        if (proposals.Count == 0)
        {
            stdout.WriteLine(status is { } filter
                ? $"No {filter.ToString().ToLowerInvariant()} proposals."
                : "No proposals yet. Run: clapper rough-cut <projectId>  (or let your agent propose edits).");
            return 0;
        }

        stdout.WriteLine($"{"ID",-24} {"Status",-10} {"Kind",-9} {"Range",-15} Reason");
        foreach (var proposal in proposals.OrderBy(p => p.Start))
        {
            stdout.WriteLine($"{proposal.Id,-24} {proposal.Status,-10} {proposal.Kind,-9} {proposal.Start,6:0.0}–{proposal.End,-6:0.0}s  {proposal.Reason}");
        }

        var waiting = proposals.Count(p => p.Status == EditStatus.Proposed);
        stdout.WriteLine();
        stdout.WriteLine(waiting == 0
            ? "Nothing waiting — every proposal has a verdict."
            : $"{waiting} waiting. Decide with: clapper accept {project.Id} <id>   |   clapper reject {project.Id} <id>");
        return 0;
    }

    private static int Decide(string[] args, TextWriter stdout, EditStatus status, string verb)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, $"{verb} <projectId> <proposalId>");
        var proposalId = options.RequirePositional(1, $"{verb} <projectId> <proposalId>");
        var store = StoreFor(options);

        var project = store.LoadProject(projectId) ?? throw new InvalidOperationException($"Project '{projectId}' not found.");
        var proposal = store.LoadProposal(project.Id, proposalId)
            ?? throw new InvalidOperationException($"Proposal '{proposalId}' not found. List them with: clapper proposals {project.Id}");

        store.SetProposalStatus(project.Id, proposalId, status);

        var acceptedCount = store.ListProposals(project.Id, EditStatus.Accepted).Count;
        stdout.WriteLine(status switch
        {
            EditStatus.Accepted => $"Accepted {proposal.Id} ({proposal.Kind}: {proposal.Reason}). The render plan now has {acceptedCount} edit(s).",
            EditStatus.Rejected => $"Rejected {proposal.Id} ({proposal.Kind}: {proposal.Reason}). It will never be rendered.",
            _ => $"Undid the decision on {proposal.Id} — it is proposed again.",
        });

        return 0;
    }

    // ---------------------------------------------------------------- event log and frames

    private static int Events(string[] args, TextWriter stdout)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "events <projectId>");
        var store = StoreFor(options);

        var project = store.LoadProject(projectId) ?? throw new InvalidOperationException($"Project '{projectId}' not found.");
        var take = ResolveTake(store, project, options.Value("take"));

        var events = store.LoadEvents(project.Id, take.Id);

        if (options.Value("kind") is { } kindText)
        {
            if (!Enum.TryParse<EventKind>(kindText, ignoreCase: true, out var kind))
            {
                throw new InvalidOperationException($"Unknown event kind '{kindText}'. Use command, focus, typing, click, marker or note.");
            }

            events = events.Where(e => e.Kind == kind).ToList();
        }

        if (options.Value("since") is { } sinceText)
        {
            var since = double.Parse(sinceText, CultureInfo.InvariantCulture);
            events = events.Where(e => e.T >= since).ToList();
        }

        if (options.Value("until") is { } untilText)
        {
            var until = double.Parse(untilText, CultureInfo.InvariantCulture);
            events = events.Where(e => e.T < until).ToList();
        }

        if (events.Count == 0)
        {
            stdout.WriteLine($"No events in the log of {take.Id}. Add some with: clapper log {project.Id} --take {take.Id} --kind command --command \"…\"");
            return 0;
        }

        foreach (var e in events)
        {
            var parts = new List<string> { $"{e.T,8:0.0}s", e.Kind.ToString().ToLowerInvariant() };
            if (e.Command is not null) parts.Add($"cmd=\"{e.Command}\"");
            if (e.ExitCode is { } code) parts.Add($"exit={code}");
            if (e.DurationMs is { } ms) parts.Add($"{ms / 1000.0:0.0}s");
            if (e.App is not null) parts.Add($"app={e.App}");
            if (e.WindowTitle is not null) parts.Add($"window=\"{e.WindowTitle}\"");
            if (e.File is not null) parts.Add($"file={e.File}" + (e.Line is { } line ? $":{line}" : string.Empty));
            if (e.CharCount is { } chars) parts.Add($"typed={chars}");
            if (e.Count is { } count) parts.Add($"clicks={count}");
            if (e.Label is not null) parts.Add($"label={e.Label}" + (e.Text is not null ? $"/{e.Text}" : string.Empty));
            if (e.Text is not null && e.Label is null) parts.Add($"\"{e.Text}\"");
            stdout.WriteLine(string.Join(' ', parts));
        }

        return 0;
    }

    private static int Frame(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "frame <projectId>");
        var store = StoreFor(options);

        var project = store.LoadProject(projectId) ?? throw new InvalidOperationException($"Project '{projectId}' not found.");
        var take = ResolveTake(store, project, options.Value("take"));

        var videoPath = ExportService.ResolveVideoPath(store, project, take);
        var time = options.Value("time") is { } timeText
            ? double.Parse(timeText, CultureInfo.InvariantCulture)
            : throw new InvalidOperationException("frame needs --time <seconds>. Example: clapper frame <projectId> --time 12.5");

        var outputPath = options.Value("out")
            ?? Path.Combine(Path.GetDirectoryName(videoPath)!, $"frame-{time:0.0}s.png".Replace(',', '.'));

        var exporter = new FfmpegExporter(new ProcessRunner(), options.Value("ffmpeg"), options.Value("ffprobe"));
        var result = exporter.ExtractFrame(videoPath, time, outputPath);
        if (!result.Success)
        {
            stderr.WriteLine($"ffmpeg failed (exit {result.ExitCode}):");
            stderr.WriteLine(result.StdErr);
            return 1;
        }

        stdout.WriteLine($"Frame at {time:0.0}s saved to {outputPath}");
        return 0;
    }

    private static int Chapters(string[] args, TextWriter stdout)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "chapters <projectId>");
        var store = StoreFor(options);

        var project = store.LoadProject(projectId) ?? throw new InvalidOperationException($"Project '{projectId}' not found.");
        var take = ResolveTake(store, project, options.Value("take"));

        var chapters = ExportService.PreviewChapters(store, project.Id, take.Id);

        if (chapters.Count == 0)
        {
            stdout.WriteLine($"No chapters yet. Propose one with: clapper log {project.Id} --take {take.Id} --kind marker --label chapter --text \"Intro\"");
            stdout.WriteLine("…or ask your agent (propose_chapter over MCP), then accept it like any other proposal.");
            return 0;
        }

        if (options.Has("youtube"))
        {
            // YouTube reads chapters from the video description: "0:00 Title", first must be 0:00.
            foreach (var (at, title) in chapters)
            {
                stdout.WriteLine(FormatYouTubeTimestamp(at) + " " + title);
            }

            return 0;
        }

        stdout.WriteLine($"Chapters of {take.Id} (output time — what the exported file contains):");
        foreach (var (at, title) in chapters)
        {
            stdout.WriteLine($"  {at,8:0.0}s  {title}");
        }

        stdout.WriteLine();
        stdout.WriteLine("Exports embed these chapters automatically. Paste them into YouTube with: clapper chapters <projectId> --youtube");
        return 0;
    }

    private static string FormatYouTubeTimestamp(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{time.Minutes}:{time.Seconds:00}";
    }

    // ---------------------------------------------------------------- brand kits

    private static int BrandKit(string[] args, TextWriter stdout)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "brandkit <projectId> [list|set]");
        var action = options.Positional.Count > 1 ? options.Positional[1].ToLowerInvariant() : "list";
        var store = StoreFor(options);

        var project = store.LoadProject(projectId) ?? throw new InvalidOperationException($"Project '{projectId}' not found.");

        if (action == "list")
        {
            var kits = store.ListBrandKits(project.Id);
            if (kits.Count == 0)
            {
                stdout.WriteLine($"No brand kits yet. Create one: clapper brandkit {project.Id} set --name \"My Brand\" --primary \"#1E5AA8\"");
                return 0;
            }

            foreach (var existing in kits)
            {
                var active = project.BrandKitId == existing.Id ? "  (active)" : string.Empty;
                stdout.WriteLine($"{existing.Id}  {existing.Name}  primary={existing.PrimaryColor} accent={existing.AccentColor}{active}");
            }

            return 0;
        }

        if (action != "set")
        {
            throw new InvalidOperationException($"Unknown brandkit action '{action}'. Use list or set.");
        }

        var kit = new BrandKit
        {
            Id = options.Value("id") ?? $"bk-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}",
            Name = options.Value("name") ?? "My Brand",
            PrimaryColor = options.Value("primary") ?? "#1E5AA8",
            AccentColor = options.Value("accent") ?? "#E91E63",
            FontFamily = options.Value("font"),
            LogoPath = options.Value("logo"),
            DisplayName = options.Value("display-name"),
        };

        if (!kit.PrimaryColor.StartsWith('#') || kit.PrimaryColor.Length != 7)
        {
            throw new InvalidOperationException($"Primary color '{kit.PrimaryColor}' must be #RRGGBB.");
        }

        store.SaveBrandKit(project.Id, kit);

        if (options.Has("activate"))
        {
            project.BrandKitId = kit.Id;
            store.SaveProject(project);
            stdout.WriteLine($"Brand kit '{kit.Name}' saved and activated — exports use its colors for letterboxing and titles.");
        }
        else
        {
            stdout.WriteLine($"Brand kit '{kit.Name}' saved ({kit.Id}). Activate with --activate, or set project.BrandKitId.");
        }

        return 0;
    }

    // ---------------------------------------------------------------- export

    private static int Export(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "export <projectId>");
        var store = StoreFor(options);

        var project = store.LoadProject(projectId) ?? throw new InvalidOperationException($"Project '{projectId}' not found.");
        var take = ResolveTake(store, project, options.Value("take"));

        var profiles = ResolveProfiles(options);
        var runner = new ProcessRunner();
        var exporter = new FfmpegExporter(runner, options.Value("ffmpeg"), options.Value("ffprobe"));
        var service = new ExportService(exporter);

        var exitCode = 0;
        foreach (var profile in profiles)
        {
            var outputPath = profiles.Count == 1
                ? options.Value("out")
                : null; // multi-profile: one timestamped file per profile, named by the store

            stdout.WriteLine($"Exporting {take.Id} as {profile.DisplayName}...");
            var result = service.Export(store, project.Id, take.Id, profile, outputPath);

            foreach (var warning in result.Warnings)
            {
                stdout.WriteLine($"warning: {warning}");
            }

            if (!result.Success)
            {
                stderr.WriteLine(result.Error);
                exitCode = 1;
                continue;
            }

            stdout.WriteLine($"Exported: {result.OutputPath}  ({result.OutputDurationSeconds:0.0}s, {result.SegmentCount} segment(s))");
        }

        return exitCode;
    }

    private static IReadOnlyList<ExportProfile> ResolveProfiles(Options options)
    {
        if (options.Has("all-profiles"))
        {
            return ExportProfile.All;
        }

        var profilesText = options.Value("profiles");
        if (profilesText is null)
        {
            return [ExportProfile.FromId(options.Value("profile") ?? "youtube")];
        }

        return [.. profilesText
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(ExportProfile.FromId)];
    }

    // ---------------------------------------------------------------- transcription and ingest

    private static int Transcribe(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "transcribe <projectId>");
        var store = StoreFor(options);

        var project = store.LoadProject(projectId) ?? throw new InvalidOperationException($"Project '{projectId}' not found.");
        var take = ResolveTake(store, project, options.Value("take"));

        var videoPath = ExportService.ResolveVideoPath(store, project, take);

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
            Count = options.Value("count") is { } countText ? int.Parse(countText, CultureInfo.InvariantCulture) : null,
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

            Record and import:
              record <projectId> [--title <t>] [--duration <s>]  Record screen (+ --mic, --camera,
                                                                 --window <title>, --test-pattern)
              add <projectId> --video <path>          Import an existing video as a take [--title <t>] [--camera <path>]
            Projects:
              new <name>                              Create a project
              list                                    List projects
              info <projectId>                        Project stats and takes
              demo                                    Generate a demo project, rough-cut it and export (needs ffmpeg)
            Edit:
              rough-cut <projectId> [--take <id>]     Run the automatic first pass; creates reviewable proposals
                                                      (transcript optional — event-log proposals work without one)
              proposals <projectId> [--status <s>]    List proposals awaiting (or having) a verdict
              accept <projectId> <proposalId>         Accept a proposal into the render plan
              reject <projectId> <proposalId>         Reject a proposal; it is never rendered
              undo <projectId> <proposalId>           Put a decided proposal back to "proposed"
              chapters <projectId> [--youtube]        Show chapters (output time); --youtube prints description lines
              frame <projectId> --time <s> [--out p]  Extract one frame as PNG (to pick zoom/blur regions)
              events <projectId> [--take <id>]        Show the event log [--kind command] [--since 10] [--until 30]
              log <projectId> --take <id>             Append an event to the log [--kind command] [--command "..."]
            Export:
              export <projectId> [--take <id>]        Render the accepted plan
                                                        [--profile youtube|shorts|linkedin|x]
                                                        [--profiles youtube,shorts | --all-profiles] [--out <file>]
              transcribe <projectId> --take <id>      Local transcription with whisper.cpp [--model ggml-base]
              ingest <projectId> --take <id>          Fold the shell hook staging file into the event log
              brandkit <projectId> list|set           Brand colors for letterboxing and titles
            Agents:
              mcp                                     Run the MCP server on stdio for Claude Code, Codex, Cursor, ...

            Options:
              --root <dir>                            Project store root (default: ~/Videos/Clapper)
              -h, --help                              Show help
              -v, --version                           Show version

            Everything stays on your machine. Nothing is uploaded, ever.
            """);
}