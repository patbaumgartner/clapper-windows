using System.Globalization;
using System.Reflection;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;
using PatBaumgartner.Clapper.Core.Export;
using PatBaumgartner.Clapper.Core.Recording;
using PatBaumgartner.Clapper.Core.Runtime;
using PatBaumgartner.Clapper.Core.Stats;
using PatBaumgartner.Clapper.Core.Storage;
using PatBaumgartner.Clapper.Core.Transcription;
using PatBaumgartner.Clapper.Mcp;

namespace PatBaumgartner.Clapper.Cli;

/// <summary>
/// The clapper command line. Every command is a thin wrapper around Clapper.Core, so what
/// works here works identically in the desktop app and over MCP.
/// </summary>
public static partial class CliApp
{
    /// <summary>The full version, "0.3.0-snapshot.12" included, without the commit hash the SDK appends.</summary>
    public static string Version { get; } = typeof(CliApp).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintHelp(stdout);
            return args.Length == 0 ? 1 : 0;
        }

        if (args.Contains("--help") || args.Contains("-h"))
        {
            PrintHelp(stdout); // "clapper record --help" must explain, not record
            return 0;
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
                "demo" => Demo(args[1..], stdout),
                "add" => Add(args[1..], stdout),
                "record" => Record(args[1..], stdout, stderr),
                "rough-cut" => RoughCut(args[1..], stdout),
                "proposals" => Proposals(args[1..], stdout),
                "captions" => Captions(args[1..], stdout),
                "recover" => Recover(args[1..], stdout, stderr),
                "delete" => Delete(args[1..], stdout, stderr),
                "devices" => Devices(args[1..], stdout),
                "doctor" => Doctor.Run(Options.Parse(args[1..]), stdout),
                "setup" => Setup.Run(Options.Parse(args[1..]), stdout),
                "sentences" => ListSentences(args[1..], stdout),
                "cut" => Cut(args[1..], stdout),
                "correct" => Correct(args[1..], stdout),
                "camera" => Camera(args[1..], stdout),
                "accept" => Decide(args[1..], stdout, EditStatus.Accepted, "accept"),
                "reject" => Decide(args[1..], stdout, EditStatus.Rejected, "reject"),
                "undo" => Decide(args[1..], stdout, EditStatus.Proposed, "undo"),
                "events" => Events(args[1..], stdout),
                "frame" => Frame(args[1..], stdout, stderr),
                "chapters" => Chapters(args[1..], stdout),
                "words" => Words(args[1..], stdout),
                "slides" => Slides(args[1..], stdout),
                "handout" => WriteHandout(args[1..], stdout),
                "brandkit" => BrandKit(args[1..], stdout),
                "export" => Export(args[1..], stdout, stderr),
                "transcribe" => Transcribe(args[1..], stdout),
                "ingest" => Ingest(args[1..], stdout),
                "log" => Log(args[1..], stdout),
                "mcp" => Mcp(args[1..]),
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

        var project = RequireProject(store, projectId);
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

        var project = RequireProject(store, projectId);

        var videoSource = options.Value("video")
            ?? (options.Positional.Count > 1 ? options.Positional[1] : null)
            ?? throw new InvalidOperationException("Usage: clapper add <projectId> --video <path> [--title <t>] [--camera <path>]");

        var take = TakeImporter.Import(store, ExporterFor(options), project.Id, videoSource, options.Value("title"), options.Value("camera"));

        stdout.WriteLine($"Added take {take.Id} to '{project.Name}': {take.DurationSeconds:0.0}s at {take.SourceWidth}x{take.SourceHeight} ({(take.HasAudio ? "with audio" : "no audio")}).");
        stdout.WriteLine($"Next: clapper rough-cut {project.Id} --take {take.Id}");
        return 0;
    }

    private static int Record(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "record <projectId>");
        var store = StoreFor(options);

        using var service = RecorderFor(options, store);

        var testPattern = options.Has("test-pattern");
        var spec = new RecordingSpec
        {
            WindowTitle = options.Value("window"),
            Region = testPattern ? null : ResolveRegion(options),
            TestPattern = testPattern,
            RecordMic = options.Has("mic") || options.Has("mic-device"),
            MicDevice = options.Value("mic-device"),
            RecordSystemSound = options.Has("system-sound"),
            RecordCamera = options.Has("camera") || options.Has("camera-device"),
            CameraDevice = options.Value("camera-device"),
            LogActivity = !options.Has("no-activity"),
            LogClickPositions = options.Has("track-clicks"),
            Framerate = (int)(options.Number("fps") ?? 30),
            SegmentSeconds = (int)(options.Number("segment-seconds") ?? 900),
            MaxDurationSeconds = options.Number("duration"),
        };

        var title = options.Value("title") ?? $"Take {DateTimeOffset.Now:yyyy-MM-dd HH:mm}";

        stdout.WriteLine($"Sources: {(spec.TestPattern ? "test pattern" : spec.WindowTitle is { } window ? $"window \"{window}\"" : "screen")}" +
            (spec.RecordMic ? " + mic" : string.Empty) + (spec.RecordSystemSound ? " + system sound" : string.Empty) + (spec.RecordCamera ? " + camera" : string.Empty));

        string takeId;
        try
        {
            takeId = service.Start(spec, projectId, title);
        }
        catch (InvalidOperationException ex)
        {
            stderr.WriteLine($"error: {ex.Message}");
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

        if (outcome.Warning is not null)
        {
            stderr.WriteLine($"warning: {outcome.Warning}");
        }

        var ingested = EventIngest.Run(store, projectId, store.LoadTake(projectId, takeId)!);
        if (ingested.Added > 0)
        {
            stdout.WriteLine($"Event log: added {ingested.Added} event(s) from your shell and editor.");
        }

        stdout.WriteLine($"Next: clapper transcribe {projectId} --take {takeId}, then clapper rough-cut {projectId} --take {takeId}");
        return 0;
    }

    private static CaptureRegion? ResolveRegion(Options options)
    {
        var displays = Displays.All();
        var choice = options.Value("monitor");
        if (choice is null)
        {
            return displays.Count > 0 ? displays[0].Region : null;
        }

        if (string.Equals(choice, "all", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return displays.FirstOrDefault(d => d.Number.ToString(CultureInfo.InvariantCulture) == choice)?.Region
            ?? throw new InvalidOperationException($"No monitor '{choice}'. See them with: clapper devices");
    }

    private static int Devices(string[] args, TextWriter stdout)
    {
        var options = Options.Parse(args);
        foreach (var display in Displays.All())
        {
            stdout.WriteLine($"monitor     {display.Number}  {display.Region.Width}x{display.Region.Height}{(display.IsPrimary ? "  (default)" : string.Empty)}");
        }

        using var service = RecorderFor(options, StoreFor(options));
        foreach (var device in service.ListDevices())
        {
            stdout.WriteLine($"{(device.IsVideo ? "camera    " : "microphone")}  \"{device.Name}\"");
        }

        stdout.WriteLine();
        stdout.WriteLine("Use them with: clapper record <projectId> --monitor 1 --mic-device \"…\" --camera-device \"…\"");
        return 0;
    }

    private static int Recover(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "recover <projectId>");
        var store = StoreFor(options);
        RequireProject(store, projectId);

        // Asking for it by hand means nothing is recording any more, so there is no need to wait.
        var interrupted = RecordingService.FindInterrupted(store, projectId, quietFor: TimeSpan.Zero);
        if (interrupted.Count == 0)
        {
            stdout.WriteLine("Nothing to recover: every recording in this project is complete.");
            return 0;
        }

        using var service = RecorderFor(options, store);
        var failed = 0;
        foreach (var take in interrupted)
        {
            var outcome = service.Finish(projectId, take.Id);
            if (outcome.Success)
            {
                stdout.WriteLine($"Recovered {take.Id} \"{take.Title}\": {outcome.DurationSeconds:0.0}s.");
                if (outcome.Warning is not null)
                {
                    stderr.WriteLine($"warning: {outcome.Warning}");
                }
            }
            else
            {
                failed++;
                stderr.WriteLine($"Could not recover {take.Id}: {outcome.Error}");
            }
        }

        return failed == 0 ? 0 : 1;
    }

    private static int Delete(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "delete <projectId> [--take <id>] --yes");
        var store = StoreFor(options);
        var project = RequireProject(store, projectId);
        var take = options.Value("take") is { } takeId ? ResolveTake(store, project, takeId) : null;
        var what = take is null ? $"project '{project.Name}' with all its takes and exports" : $"take '{take.Title}'";

        if (!options.Has("yes"))
        {
            stderr.WriteLine($"This deletes {what} for good. Add --yes to do it.");
            return 1;
        }

        if (take is null)
        {
            store.DeleteProject(project.Id);
        }
        else
        {
            store.DeleteTake(project.Id, take.Id);
        }

        stdout.WriteLine($"Deleted {what}.");
        return 0;
    }

    // ---------------------------------------------------------------- demo and editing

    private static int Demo(string[] args, TextWriter stdout)
    {
        var options = Options.Parse(args);
        var store = StoreFor(options);

        var result = DemoProject.Create(store, ExporterFor(options), new ProcessRunner(), stdout);

        stdout.WriteLine();
        stdout.WriteLine($"Open the project:            {store.ProjectDirectory(result.ProjectId)}");
        stdout.WriteLine($"Watch the rough-cut export:  {result.ExportPath}");
        stdout.WriteLine($"Try the agent workflow:      clapper mcp   (then ask your agent to list_projects)");
        return 0;
    }

    private static int RoughCut(string[] args, TextWriter stdout)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "rough-cut <projectId>");
        var store = StoreFor(options);

        var project = RequireProject(store, projectId);
        var take = ResolveTake(store, project, options.Value("take"));

        var proposals = RoughCutEngine.Run(store, project.Id, take);
        var hasTranscript = store.LoadTranscript(project.Id, take.Id) is not null;

        var autoApprove = options.Has("auto-approve");
        if (autoApprove)
        {
            foreach (var proposal in proposals)
            {
                store.SetProposalStatus(project.Id, proposal.Id, EditStatus.Accepted);
            }
        }

        var saved = ProjectStats.SavedSeconds(proposals);
        stdout.WriteLine($"Rough cut found {proposals.Count} proposal(s), saving about {saved:0.0}s.");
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

        var project = RequireProject(store, projectId);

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
        var usage = $"{verb} <projectId> <proposalId>... | {verb} <projectId> --all [--take <id>]";
        var projectId = options.RequirePositional(0, usage);
        var store = StoreFor(options);
        var project = RequireProject(store, projectId);

        var ids = options.Has("all")
            ? store.ListProposals(project.Id)
                .Where(p => status == EditStatus.Proposed ? p.Status != EditStatus.Proposed : p.Status == EditStatus.Proposed)
                .Where(p => options.Value("take") is not { } takeId || p.TakeId == takeId)
                .Select(p => p.Id)
                .ToList()
            : [.. options.Positional.Skip(1), .. options.Value("id") is { } id ? new[] { id } : []];

        if (ids.Count == 0)
        {
            stdout.WriteLine(options.Has("all") ? "Nothing to decide." : $"Usage: {usage}");
            return options.Has("all") ? 0 : 1;
        }

        // Look everything up first, so a typo in the last id does not leave half of them decided.
        var proposals = ids.Select(proposalId => store.LoadProposal(project.Id, proposalId)
            ?? throw new InvalidOperationException($"Proposal '{proposalId}' not found. List them with: clapper proposals {project.Id}")).ToList();

        foreach (var proposal in proposals)
        {
            store.SetProposalStatus(project.Id, proposal.Id, status);
            stdout.WriteLine(status switch
            {
                EditStatus.Accepted => $"Accepted {proposal.Id} ({proposal.Kind}: {proposal.Reason}).",
                EditStatus.Rejected => $"Rejected {proposal.Id} ({proposal.Kind}: {proposal.Reason}). It will never be rendered.",
                _ => $"Undid the decision on {proposal.Id} — it is proposed again.",
            });
        }

        stdout.WriteLine($"The render plan now has {store.LoadPlan(project.Id).Count} edit(s).");
        return 0;
    }

    // ---------------------------------------------------------------- event log and frames

    private static int Events(string[] args, TextWriter stdout)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "events <projectId>");
        var store = StoreFor(options);

        var project = RequireProject(store, projectId);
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

        if (options.Number("since") is { } since)
        {
            events = events.Where(e => e.T >= since).ToList();
        }

        if (options.Number("until") is { } until)
        {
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
            if (e is { X: { } x, Y: { } y }) parts.Add($"at={x:0.00},{y:0.00}");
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

        var project = RequireProject(store, projectId);
        var take = ResolveTake(store, project, options.Value("take"));

        var videoPath = ExportService.ResolveVideoPath(store, project, take);
        var time = options.Number("time")
            ?? throw new InvalidOperationException("frame needs --time <seconds>. Example: clapper frame <projectId> --time 12.5");

        var outputPath = options.Value("out")
            ?? Path.Combine(Path.GetDirectoryName(videoPath)!, $"frame-{time:0.0}s.png".Replace(',', '.'));

        var result = ExporterFor(options).ExtractFrame(videoPath, time, outputPath);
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

        var project = RequireProject(store, projectId);
        var joins = JoinsTakes(store, project, options, out var takeIds);
        var take = joins ? null : ResolveTake(store, project, options.Value("take"));

        var chapters = take is null
            ? ExportService.PreviewJoinedChapters(store, project.Id, takeIds)
            : ExportService.PreviewChapters(store, project.Id, take.Id);

        if (chapters.Count == 0)
        {
            if (take is null)
            {
                stdout.WriteLine("No chapters: these takes have nothing to export.");
                return 0;
            }

            stdout.WriteLine($"No chapters yet. Propose one with: clapper log {project.Id} --take {take.Id} --kind marker --label chapter --text \"Intro\"");
            stdout.WriteLine($"With slides, each can be one: clapper slides {project.Id} --take {take.Id}");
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

        stdout.WriteLine($"Chapters of {take?.Id ?? "the joined video"} (output time — what the exported file contains):");
        foreach (var (at, title) in chapters)
        {
            stdout.WriteLine($"  {at,8:0.0}s  {title}");
        }

        stdout.WriteLine();
        stdout.WriteLine("Exports embed these chapters automatically. Paste them into YouTube with: clapper chapters <projectId> --youtube");
        return 0;
    }

    private static int Captions(string[] args, TextWriter stdout)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "captions <projectId> [--take <id>] [--vtt] [--out <file>]");
        var store = StoreFor(options);
        var project = RequireProject(store, projectId);
        var take = ResolveTake(store, project, options.Value("take"));

        var cues = ExportService.PreviewCaptions(store, project.Id, take.Id);
        if (cues.Count == 0)
        {
            stdout.WriteLine($"No captions: transcribe the take first with: clapper transcribe {project.Id} --take {take.Id}");
            return 1;
        }

        var text = options.Has("vtt") ? CaptionBuilder.ToVtt(cues) : CaptionBuilder.ToSrt(cues);
        if (options.Value("out") is { } path)
        {
            File.WriteAllText(path, text);
            stdout.WriteLine($"Saved {cues.Count} caption(s) to {path}");
        }
        else
        {
            stdout.Write(text);
        }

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

        var project = RequireProject(store, projectId);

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
            LogoPath = options.Value("logo") is { } logoPath ? Path.GetFullPath(logoPath) : null,
        };

        foreach (var color in new[] { kit.PrimaryColor, kit.AccentColor })
        {
            if (!Core.Domain.BrandKit.IsHexColor(color))
            {
                throw new InvalidOperationException($"'{color}' is not a color. Use #RRGGBB, for example #1E5AA8.");
            }
        }

        if (kit.LogoPath is { } logo && !File.Exists(logo))
        {
            throw new InvalidOperationException($"Logo not found: {logo}");
        }

        store.SaveBrandKit(project.Id, kit);

        if (options.Has("activate"))
        {
            project.BrandKitId = kit.Id;
            store.SaveProject(project);
            stdout.WriteLine($"Brand kit '{kit.Name}' saved and activated — exports now use it.");
        }
        else
        {
            stdout.WriteLine($"Brand kit '{kit.Name}' saved ({kit.Id}). Add --activate to use it for exports.");
        }

        return 0;
    }

    // ---------------------------------------------------------------- export

    private static int Export(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "export <projectId>");
        var store = StoreFor(options);

        var project = RequireProject(store, projectId);
        var joins = JoinsTakes(store, project, options, out var takeIds);
        var take = joins ? null : ResolveTake(store, project, options.Value("take"));
        var what = take?.Id ?? (takeIds is null ? "all takes" : string.Join(" + ", takeIds));

        var profiles = ResolveProfiles(options);
        var service = new ExportService(ExporterFor(options));
        var exportOptions = new ExportOptions
        {
            Camera = options.Choice("camera", CameraPosition.BottomRight),
            Captions = options.Choice("captions", CaptionMode.Off),
            Background = options.Choice("background", FrameBackground.Solid),
            CleanVoice = options.Has("clean-voice"),
        };

        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += onCancel;

        var exitCode = 0;
        foreach (var profile in profiles)
        {
            var outputPath = profiles.Count == 1
                ? options.Value("out")
                : null; // multi-profile: one timestamped file per profile, named by the store

            stdout.WriteLine($"Exporting {what} as {profile.DisplayName}...");
            ExportResult result;
            try
            {
                result = take is null
                    ? service.ExportJoined(store, project.Id, takeIds, profile, outputPath, exportOptions, ProgressBar(), cancellation.Token)
                    : service.Export(store, project.Id, take.Id, profile, outputPath, exportOptions, ProgressBar(), cancellation.Token);
            }
            catch (OperationCanceledException)
            {
                stderr.WriteLine("Export canceled; the unfinished file was removed.");
                exitCode = 130;
                break;
            }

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

        Console.CancelKeyPress -= onCancel;
        return exitCode;
    }

    /// <summary>A percentage that updates in place; nothing when the output goes to a file or a pipe.</summary>
    private static PercentLine? ProgressBar() => Console.IsErrorRedirected ? null : new PercentLine();

    /// <summary>Writes right away. Progress&lt;T&gt; would hand several values in a row to several threads, and they arrive mixed up.</summary>
    private sealed class PercentLine : IProgress<double>
    {
        public void Report(double value) => Console.Error.Write(value >= 1 ? "\r       \r" : $"\r  {value,4:P0} ");
    }

    private static IReadOnlyList<ExportProfile> ResolveProfiles(Options options)
    {
        if (options.Has("all-profiles"))
        {
            return ExportProfile.Videos;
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

    private static int Transcribe(string[] args, TextWriter stdout)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "transcribe <projectId>");
        var store = StoreFor(options);
        var project = RequireProject(store, projectId);
        var take = ResolveTake(store, project, options.Value("take"));

        stdout.WriteLine("Transcribing on this machine. A long take needs a few minutes…");
        var transcript = new TranscriptionService(new ProcessRunner(), options.Value("ffmpeg")).Transcribe(
            store, project.Id, take.Id, new TranscriptionOptions
            {
                WhisperPath = options.Value("whisper"),
                Model = options.Value("model"),
                ModelPath = options.Value("model-path"),
                Language = options.Value("language") ?? "auto",
            }, ProgressBar());

        stdout.WriteLine($"Transcribed {transcript.Words.Count} words in {transcript.Segments.Count} segments (language: {transcript.Language}).");
        stdout.WriteLine($"Saved: {store.TranscriptPath(project.Id, take.Id)}");
        stdout.WriteLine($"Next: clapper rough-cut {project.Id} --take {take.Id}");
        return 0;
    }

    private static int Ingest(string[] args, TextWriter stdout)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "ingest <projectId>");
        var store = StoreFor(options);
        var project = RequireProject(store, projectId);
        var take = ResolveTake(store, project, options.Value("take"));

        var stagingPath = ProjectStore.StagingFilePath;
        if (!File.Exists(stagingPath))
        {
            stdout.WriteLine($"No staging file at {stagingPath}. Install a shell hook or the VS Code extension first (see tools/).");
            return 0;
        }

        var result = EventIngest.Run(store, project.Id, take, stagingPath);
        stdout.WriteLine($"Ingested {result.Added} event(s) from {stagingPath}.");
        if (result.OutsideTake > 0)
        {
            stdout.WriteLine($"{result.OutsideTake} event(s) happened before or after this take and were left out.");
        }

        if (result.Unreadable > 0)
        {
            stdout.WriteLine($"{result.Unreadable} line(s) could not be read and were skipped.");
        }

        return 0;
    }

    private static int Log(string[] args, TextWriter stdout)
    {
        var options = Options.Parse(args);
        var projectId = options.RequirePositional(0, "log <projectId>");
        var store = StoreFor(options);

        var project = RequireProject(store, projectId);
        var take = ResolveTake(store, project, options.Value("take"));

        var kindText = options.Value("kind") ?? "note";
        if (!Enum.TryParse<EventKind>(kindText, ignoreCase: true, out var kind))
        {
            throw new InvalidOperationException($"Unknown event kind '{kindText}'. Use command, focus, typing, click, marker or note.");
        }

        var now = DateTimeOffset.UtcNow;
        var record = new EventRecord
        {
            T = options.Number("time") ?? Math.Max(0, (now - take.StartedAt).TotalSeconds),
            At = options.Has("time") ? null : now,
            Kind = kind,
            Command = options.Value("command"),
            ExitCode = (int?)options.Number("exit"),
            DurationMs = (long?)options.Number("duration-ms"),
            App = options.Value("app"),
            WindowTitle = options.Value("window"),
            File = options.Value("file"),
            Line = (int?)options.Number("line"),
            CharCount = (int?)options.Number("chars"),
            Count = (int?)options.Number("count"),
            Label = options.Value("label"),
            Text = options.Value("text"),
        };

        store.OpenEventLog(project.Id, take.Id).Append(record);
        stdout.WriteLine($"Logged {kind} event at {record.T:0.0}s. Secrets in command/text are masked automatically.");
        return 0;
    }

    private static int Mcp(string[] args)
    {
        var options = Options.Parse(args);
        var store = StoreFor(options);
        var server = new McpServer(store, ExporterFor(options), Version);

        Console.Error.WriteLine($"clapper MCP server on stdio (protocol {McpServer.LatestProtocolVersion}). Press Ctrl+C to stop.");
        server.RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput()).GetAwaiter().GetResult();
        return 0;
    }

    // ---------------------------------------------------------------- helpers

    private static ProjectStore StoreFor(Options options) =>
        new(options.Value("root") ?? ProjectStore.DefaultRoot);

    private static FfmpegExporter ExporterFor(Options options) =>
        new(new ProcessRunner(), options.Value("ffmpeg"), options.Value("ffprobe"));

    private static RecordingService RecorderFor(Options options, ProjectStore store) =>
        new(store, new ScreenRecorder(new ProcessRunner(), options.Value("ffmpeg"), options.Value("ffprobe")), ExporterFor(options));

    private static Project RequireProject(ProjectStore store, string projectId) =>
        store.LoadProject(projectId)
            ?? throw new InvalidOperationException($"Project '{projectId}' not found. See them with: clapper list");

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

    private static readonly string[] TakeOptions = ["take", "takes", "all-takes"];

    /// <summary>
    /// Reads --all-takes and --takes. True when several takes become one video; then
    /// <paramref name="takeIds"/> holds them in order, or null for all of them.
    /// </summary>
    private static bool JoinsTakes(ProjectStore store, Project project, Options options, out IReadOnlyList<string>? takeIds)
    {
        takeIds = null;
        var given = TakeOptions.Where(options.Has).ToList();
        if (given.Count > 1)
        {
            throw new InvalidOperationException($"Use only one of {string.Join(" and ", given.Select(name => $"--{name}"))}.");
        }

        if (options.Has("all-takes"))
        {
            return store.ListTakes(project.Id).Count > 0
                ? true
                : throw new InvalidOperationException($"Project '{project.Id}' has no takes.");
        }

        if (!options.Has("takes"))
        {
            return false;
        }

        takeIds = (options.Value("takes") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (takeIds.Count == 0)
        {
            throw new InvalidOperationException("--takes needs take ids in the order you want, for example --takes take-1,take-2");
        }

        foreach (var id in takeIds)
        {
            ResolveTake(store, project, id);
        }

        return true;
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
            clapper {Version} — the open-source recorder that knows what you did

            Usage: clapper <command> [options]

            Start here:
              doctor                                  Check that this machine has everything Clapper needs
              setup [ffmpeg] [whisper]                Download what is missing: ffmpeg, and speech to text
              demo                                    Build a demo project and export it (no camera needed)

            Projects:
              new <name>                              Create a project
              list                                    List projects
              info <projectId>                        Takes and time saved
              delete <projectId> [--take <id>] --yes  Delete a project, or one take

            Record and import:
              record <projectId> [--title <t>]        Record the screen until Ctrl+C [--duration <seconds>] [--fps 30]
                  --monitor <n|all>                   Which monitor (default: the main one)
                  --window <title>                    One window, found by a part of its title
                  --mic, --mic-device <name>          Your voice
                  --system-sound                      What the computer plays: videos, calls, notifications
                  --camera, --camera-device <name>    Your camera, kept as a separate file
                  --track-clicks                      Log click positions for zoom proposals (off by default)
                  --no-activity                       Do not log the front window and key counts
              devices                                 List monitors, cameras and microphones
              add <projectId> --video <file>          Import a video as a take [--title <t>] [--camera <file>]
              recover <projectId>                     Finish recordings that were interrupted by a crash

            What happened:
              ingest <projectId> [--take <id>]        Bring in events from the shell hook and VS Code
              log <projectId> [--take <id>]           Add one event [--kind command] [--command "…"] [--time 12]
              words <projectId> [--add "DDD, CQRS"]   Names and terms to listen for [--remove DDD]
              events <projectId> [--take <id>]        Show the event log [--kind command] [--since 10] [--until 30]
              transcribe <projectId> [--take <id>]    Speech to text with whisper.cpp [--language de] [--model ggml-small]

            Edit:
              rough-cut <projectId> [--take <id>]     Propose a first edit [--auto-approve]
              proposals <projectId> [--status <s>]    List proposals
              accept <projectId> <id>... | --all      Accept proposals into the video
              reject <projectId> <id>... | --all      Reject proposals
              undo <projectId> <id>... | --all        Take a decision back
              sentences <projectId> [--take <id>]     What was said, one numbered sentence per line
              cut <projectId> --sentences 3,7-9       Cut whole sentences [--restore brings them back]
              cut <projectId> --from 1:10 --to 1:25   Cut a time range
              correct <projectId> --sentence 12       Put right what was misheard, for text and captions
                  --text "What was said."             The whole sentence the way it should read
              correct <projectId> --replace arkunit   The same word wherever it was said [--take <id>]
                  --with ArchUnit                     What it should be
              camera <projectId> --at 2:30            Where you are in the picture from then on [--to 5:00]
                  --place <corner>|center|full|hidden A corner is bottomRight, bottomLeft, topRight or topLeft
                  --place 0.3,0.6                     Anywhere: the middle of the circle, as shares of the picture
                  --size 0.4                          Share of the height of the picture (default 0.25)
              slides <projectId> [--take <id>]        Suggest a chapter for every slide
              chapters <projectId> [--youtube]        Chapters in the time of the finished video [--all-takes]
              captions <projectId> [--vtt] [--out f]  Captions in the time of the finished video
              frame <projectId> --time <s> [--out f]  Save one frame as PNG

            Export:
              export <projectId> [--take <id>]        Render the accepted edits [--out <file>]
                  --all-takes                         All takes in one video, as they were recorded
                  --takes <id>,<id>                   These takes in one video, in this order
                  --profile youtube|shorts|linkedin|x|gif
                  --profiles youtube,shorts           Several at once, or --all-profiles
                  --captions srt|vtt|burn             Subtitle file, or rendered into the picture
                  --camera bottomRight|bottomLeft|topRight|topLeft|off
                  --background solid|blur             What fills the frame around the video
                  --clean-voice                       Less noise, even loudness
              handout <projectId> [--take <id>]       One page to read: every slide with what was said [--all-takes] [--out f]
              brandkit <projectId> set                Colors, font and logo [--name] [--primary "#1E5AA8"] [--accent]
                                                      [--font] [--logo <png>] [--activate]; "list" shows them

            Agents:
              mcp                                     MCP server on stdio for Claude Code, Codex, Cursor, …

            Everywhere:
              --root <dir>                            Project folder (default: CLAPPER_ROOT or Videos/Clapper)
              --ffmpeg <path>, --ffprobe <path>       Use this ffmpeg instead of the one on PATH

            Everything stays on your machine. Nothing is uploaded, ever. Only setup goes online, to download.
            """);
}
