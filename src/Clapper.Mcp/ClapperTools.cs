using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;
using PatBaumgartner.Clapper.Core.Export;
using PatBaumgartner.Clapper.Core.Runtime;
using PatBaumgartner.Clapper.Core.Stats;
using PatBaumgartner.Clapper.Core.Slides;
using PatBaumgartner.Clapper.Core.Storage;
using PatBaumgartner.Clapper.Core.Transcription;

namespace PatBaumgartner.Clapper.Mcp;

/// <summary>
/// Builds the full Clapper tool surface. Every tool works on plain files through
/// <see cref="ProjectStore"/>, so an agent and the desktop app always see the same data.
/// </summary>
public static class ClapperTools
{
    /// <summary>Instructions shown to agents when they connect.</summary>
    public const string Instructions = """
        Clapper records tutorials and lectures and keeps an event log of what happened while the user recorded.
        Workflow: list_projects, then get_sentences and get_event_log to understand a take, then propose edits
        (propose_sentence_cuts, propose_cut, propose_speed_up, propose_zoom, propose_blur, propose_camera, propose_chapter, propose_title) or run rough_cut
        for an automatic first pass. Every proposal waits for the user to accept it - never apply anything yourself.
        Use log_event to record what happened (a file:line you edited, a command you ran) so the event log stays
        complete. Look at the screen with get_frame before proposing a zoom, a blur or a place for the camera. export_video renders the accepted plan, embeds chapters and can render several profiles at once.
        Secrets in the event log are masked before they reach disk.
        """;

    public static IReadOnlyList<Tool> BuildAll(ProjectStore store, FfmpegExporter exporter)
    {
        var ctx = new Context(store, exporter);
        return
        [
            new Tool("list_projects", "Lists every Clapper project with its id, name and take count.",
                ToolArgs.ObjectSchema(), ctx.ListProjects),
            new Tool("get_project", "Project details: takes with durations and status, plus headline stats.",
                ToolArgs.ObjectSchema(("projectId", ToolArgs.StringProperty("Project id from list_projects."), true)),
                ctx.GetProject),
            new Tool("get_transcript", "Word-timed transcript of a take (or the only take). Words carry start/end seconds.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("takeId", ToolArgs.StringProperty("Take id; omit when the project has a single take."), false)),
                ctx.GetTranscript),
            new Tool("get_sentences", "What was said, one numbered sentence per line with its time; the easiest way to read a take and to decide which sentences should go.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("takeId", ToolArgs.StringProperty("Take id; omit when the project has a single take."), false)),
                ctx.GetSentences),
            new Tool("get_event_log", "What happened during the recording: terminal commands with exit codes, focus changes, typing and click counts, markers. Secrets are already masked.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("takeId", ToolArgs.StringProperty("Take id; omit when the project has a single take."), false),
                    ("kind", ToolArgs.StringProperty("Only this event kind: command, focus, typing, click, marker, note."), false),
                    ("since", ToolArgs.NumberProperty("Only events at or after this second."), false),
                    ("until", ToolArgs.NumberProperty("Only events before this second."), false)),
                ctx.GetEventLog),
            new Tool("list_proposals", "Edit proposals for a project, newest first. status: proposed, accepted or rejected.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("status", ToolArgs.StringProperty("Filter by status."), false)),
                ctx.ListProposals),
            new Tool("propose_cut", "Proposes removing a time range from a take. The user must accept it before anything changes.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("takeId", ToolArgs.StringProperty("Take id."), true),
                    ("start", ToolArgs.NumberProperty("Start seconds in the take."), true),
                    ("end", ToolArgs.NumberProperty("End seconds in the take."), true),
                    ("reason", ToolArgs.StringProperty("Why this cut helps; shown to the user."), true)),
                ctx.ProposeCut),
            new Tool("propose_speed_up", "Proposes playing a range faster instead of cutting it - the right move for builds and test runs, because viewers still see them finish.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("takeId", ToolArgs.StringProperty("Take id."), true),
                    ("start", ToolArgs.NumberProperty("Start seconds."), true),
                    ("end", ToolArgs.NumberProperty("End seconds."), true),
                    ("speed", ToolArgs.NumberProperty("Playback speed, e.g. 4 for 4x. Defaults to 4."), false),
                    ("reason", ToolArgs.StringProperty("Why; shown to the user."), true)),
                ctx.ProposeSpeedUp),
            new Tool("propose_zoom", "Proposes zooming into a frame region while a range plays - e.g. onto the line of code being typed.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("takeId", ToolArgs.StringProperty("Take id."), true),
                    ("start", ToolArgs.NumberProperty("Start seconds."), true),
                    ("end", ToolArgs.NumberProperty("End seconds."), true),
                    ("x", ToolArgs.NumberProperty("Region left edge, 0..1 of frame width."), true),
                    ("y", ToolArgs.NumberProperty("Region top edge, 0..1 of frame height."), true),
                    ("width", ToolArgs.NumberProperty("Region width, 0..1."), true),
                    ("height", ToolArgs.NumberProperty("Region height, 0..1."), true),
                    ("reason", ToolArgs.StringProperty("Why; shown to the user."), true)),
                ctx.ProposeZoom),
            new Tool("propose_blur", "Proposes blurring a frame region - e.g. an API key or password visible on screen.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("takeId", ToolArgs.StringProperty("Take id."), true),
                    ("start", ToolArgs.NumberProperty("Start seconds."), true),
                    ("end", ToolArgs.NumberProperty("End seconds."), true),
                    ("x", ToolArgs.NumberProperty("Region left edge, 0..1."), true),
                    ("y", ToolArgs.NumberProperty("Region top edge, 0..1."), true),
                    ("width", ToolArgs.NumberProperty("Region width, 0..1."), true),
                    ("height", ToolArgs.NumberProperty("Region height, 0..1."), true),
                    ("reason", ToolArgs.StringProperty("Why; shown to the user."), true)),
                ctx.ProposeBlur),
            new Tool("propose_camera", "Proposes where the person is in the picture during a time range, for takes with a camera: a round picture in a corner or anywhere else, the whole frame (introductions, questions to the audience), or hidden (when it covers something). Moves glide smoothly. Outside of these ranges the camera stays in the corner the export picks.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("takeId", ToolArgs.StringProperty("Take id."), true),
                    ("start", ToolArgs.NumberProperty("Start seconds in the take."), true),
                    ("end", ToolArgs.NumberProperty("End seconds in the take."), true),
                    ("place", ToolArgs.StringProperty("bottomRight, bottomLeft, topRight, topLeft, center, full, hidden, or the middle of the circle as two shares of the picture, e.g. \"0.3,0.6\"."), true),
                    ("size", ToolArgs.NumberProperty("Diameter as a share of the picture's shorter side, 0.08 to 1. Default 0.25."), false),
                    ("reason", ToolArgs.StringProperty("Why; shown to the user."), true)),
                ctx.ProposeCamera),
            new Tool("propose_sentence_cuts", "Proposes cutting whole sentences by their number in get_sentences. Better than propose_cut for speech: the cut falls into the pauses, so nothing of the neighbors is clipped.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("takeId", ToolArgs.StringProperty("Take id."), true),
                    ("sentences", ToolArgs.StringProperty("Numbers and ranges, e.g. \"3,7-9\"."), true),
                    ("reason", ToolArgs.StringProperty("Why; shown to the user."), true)),
                ctx.ProposeSentenceCuts),
            new Tool("correct_transcript", "Puts right what speech to text misheard, such as names and technical terms. Captions and sentences use the new text; the times of the words and the video stay as they are. Give sentence and text for one sentence, or wrong and right for a word everywhere. It applies at once, so use it after the user agrees, never on your own.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("takeId", ToolArgs.StringProperty("Take id; omit when the project has a single take."), false),
                    ("sentence", ToolArgs.NumberProperty("Number of the sentence in get_sentences."), false),
                    ("text", ToolArgs.StringProperty("The whole sentence as it was really said."), false),
                    ("wrong", ToolArgs.StringProperty("The word, or the few in a row, that were misheard."), false),
                    ("right", ToolArgs.StringProperty("What it should be."), false)),
                ctx.CorrectTranscript),
            new Tool("propose_chapter", "Proposes a chapter marker at a point in time. Chapters are embedded into exported MP4s (mapped to output time) and printed as YouTube description lines by `clapper chapters --youtube`.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("takeId", ToolArgs.StringProperty("Take id."), true),
                    ("at", ToolArgs.NumberProperty("Chapter time in seconds."), true),
                    ("title", ToolArgs.StringProperty("Chapter title."), true)),
                ctx.ProposeChapter),
            new Tool("find_slides", "Finds every new slide in a recorded presentation and proposes a chapter for each, named after the title on the slide on Windows and numbered elsewhere. Look at numbered ones with get_frame and propose better names with propose_chapter. Not useful for coding tutorials. Takes minutes for a long take.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("takeId", ToolArgs.StringProperty("Take id; omit when the project has a single take."), false)),
                ctx.FindSlides),
            new Tool("propose_title", "Proposes a title overlay (a lower third) with text over a time range — e.g. the section name while it plays. Rendered with the project's brand colors.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("takeId", ToolArgs.StringProperty("Take id."), true),
                    ("start", ToolArgs.NumberProperty("Start seconds in the take."), true),
                    ("end", ToolArgs.NumberProperty("End seconds in the take."), true),
                    ("text", ToolArgs.StringProperty("The title text."), true),
                    ("reason", ToolArgs.StringProperty("Why; shown to the user."), false)),
                ctx.ProposeTitle),
            new Tool("accept_proposal", "Accepts a proposal so it becomes part of the render plan. Use after the user agrees, never on your own.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("proposalId", ToolArgs.StringProperty("Proposal id from list_proposals."), true)),
                ctx.AcceptProposal),
            new Tool("reject_proposal", "Rejects a proposal; it is kept for audit and never rendered.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("proposalId", ToolArgs.StringProperty("Proposal id."), true)),
                ctx.RejectProposal),
            new Tool("rough_cut", "Runs the built-in first pass over a take: removes filler words, pauses, dead air, doubled words and detected restarts, and speeds up build and test runs instead of cutting them. Results are proposals; set autoApprove only when the user explicitly asked for no review.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("takeId", ToolArgs.StringProperty("Take id; omit when the project has a single take."), false),
                    ("autoApprove", ToolArgs.FlagProperty("Set to true to accept every proposal immediately. Default false."), false)),
                ctx.RoughCut),
            new Tool("flag_retake", "Marks a point in the take as the start or end of a retake the user flagged while recording. A start/end pair becomes a cut proposal through rough_cut.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("takeId", ToolArgs.StringProperty("Take id."), true),
                    ("time", ToolArgs.NumberProperty("Seconds in the take."), true),
                    ("phase", ToolArgs.StringProperty("\"start\" or \"end\"."), true)),
                ctx.FlagRetake),
            new Tool("log_event", "Appends an event to the take's event log (secrets are masked before they reach disk). Use it to record what happened while recording: the file:line you edited (kind=focus), a command you ran (kind=command), typing/click buckets, or a chapter marker (kind=marker, label=chapter, text=the title).",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("takeId", ToolArgs.StringProperty("Take id; omit when the project has a single take."), false),
                    ("kind", ToolArgs.StringProperty("command, focus, typing, click, marker or note."), true),
                    ("time", ToolArgs.NumberProperty("Seconds into the take; defaults to now."), false),
                    ("command", ToolArgs.StringProperty("For kind=command: the command line."), false),
                    ("exitCode", ToolArgs.NumberProperty("For kind=command: the exit code."), false),
                    ("durationMs", ToolArgs.NumberProperty("For kind=command: how long it ran, in milliseconds."), false),
                    ("app", ToolArgs.StringProperty("For kind=focus: the focused app."), false),
                    ("window", ToolArgs.StringProperty("For kind=focus: the window title."), false),
                    ("file", ToolArgs.StringProperty("For kind=focus: the file in focus."), false),
                    ("line", ToolArgs.NumberProperty("For kind=focus: the line in focus."), false),
                    ("charCount", ToolArgs.NumberProperty("For kind=typing: characters typed."), false),
                    ("count", ToolArgs.NumberProperty("For kind=click: clicks."), false),
                    ("label", ToolArgs.StringProperty("Marker label, e.g. \"chapter\" or \"retake\"."), false),
                    ("text", ToolArgs.StringProperty("Free text: the chapter title, or the note."), false)),
                ctx.LogEvent),
            new Tool("get_stats", "Recorded time, proposal counts and estimated saved time for a project.",
                ToolArgs.ObjectSchema(("projectId", ToolArgs.StringProperty("Project id."), true)),
                ctx.GetStats),
            new Tool("list_export_profiles", "Export targets: youtube, shorts, linkedin, x and gif with their resolutions.",
                ToolArgs.ObjectSchema(), Context.ListExportProfiles),
            new Tool("export_video", "Renders the accepted edit plan of a take into a final video with ffmpeg: trims, speed-ups, zooms, blurs, title overlays and embedded chapters. With takeIds, several takes become one video. Requires each take to have a recorded video file and ffmpeg on PATH.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("takeId", ToolArgs.StringProperty("Take id; omit when the project has a single take."), false),
                    ("takeIds", ToolArgs.StringListProperty("Join these takes into one video, in this order, each with its own accepted edits. Use instead of takeId. Without accepted chapters, each take's title becomes a chapter."), false),
                    ("profile", ToolArgs.StringProperty("youtube, shorts, linkedin, x or gif. Defaults to youtube."), false),
                    ("profiles", ToolArgs.StringProperty("Comma-separated profiles to render at once (remixes), e.g. \"youtube,shorts\". Overrides profile."), false),
                    ("captions", ToolArgs.StringProperty("off, srt, vtt (a file next to the video) or burn (rendered into the picture). Needs a transcript. Default off."), false),
                    ("camera", ToolArgs.StringProperty("Corner of the camera bubble: bottomRight, bottomLeft, topRight, topLeft or off. Default bottomRight."), false),
                    ("background", ToolArgs.StringProperty("solid or blur: what fills the frame around a video of another shape. Default solid."), false),
                    ("cleanVoice", ToolArgs.FlagProperty("Reduce noise and level the voice."), false),
                    ("outputPath", ToolArgs.StringProperty("Where to write the file; defaults into the project's exports folder. Only used for a single profile."), false)),
                ctx.ExportVideo),
            new Tool("get_frame", "Returns one frame as an image, and saves it as PNG, so you can look at what is on screen before proposing a zoom or blur.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("takeId", ToolArgs.StringProperty("Take id; omit when the project has a single take."), false),
                    ("time", ToolArgs.NumberProperty("Seconds into the take."), true),
                    ("outputPath", ToolArgs.StringProperty("PNG path; defaults next to the take's video file."), false)),
                ctx.GetFrame),
            new Tool("get_captions", "Captions (SubRip) of a take in the time of the finished video: cut words are gone, times follow the accepted edits.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("takeId", ToolArgs.StringProperty("Take id; omit when the project has a single take."), false)),
                ctx.GetCaptions),
            new Tool("write_handout", "Writes the handout of a lecture: a PDF (a web page where no browser can print one) with a picture of every chapter or slide and what was said to it, without what was cut. Needs a transcript; accepted chapters divide it, so find_slides first. Goes into the project's exports folder.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("takeId", ToolArgs.StringProperty("Take id; omit when the project has a single take."), false),
                    ("takeIds", ToolArgs.StringListProperty("One handout for these takes, in this order. Use instead of takeId."), false)),
                ctx.WriteHandout),
            new Tool("transcribe", "Transcribes a take on this machine with whisper.cpp, so transcript, captions and filler-word cuts become available. Can take minutes; needs whisper-cli and a model.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("takeId", ToolArgs.StringProperty("Take id; omit when the project has a single take."), false),
                    ("language", ToolArgs.StringProperty("Spoken language such as en or de. Detected when omitted."), false),
                    ("words", ToolArgs.StringProperty("Names and terms that come up, with commas, e.g. from the slides: \"Kubernetes, ArchUnit\". They are heard right more often, and are remembered for the project."), false)),
                ctx.Transcribe),
            new Tool("create_project", "Creates an empty project.",
                ToolArgs.ObjectSchema(("name", ToolArgs.StringProperty("Project name."), true)),
                ctx.CreateProject),
            new Tool("import_video", "Copies an existing video file into a project as a new take. The original stays where it is.",
                ToolArgs.ObjectSchema(
                    ("projectId", ToolArgs.StringProperty("Project id."), true),
                    ("videoPath", ToolArgs.StringProperty("Absolute path of the video."), true),
                    ("title", ToolArgs.StringProperty("Take title; defaults to the file name."), false),
                    ("cameraPath", ToolArgs.StringProperty("Absolute path of a matching camera recording."), false)),
                ctx.ImportVideo),
        ];
    }

    private sealed class Context(ProjectStore store, FfmpegExporter exporter)
    {
        public ProjectStore Store { get; } = store;
        public FfmpegExporter Exporter { get; } = exporter;

        // ------------------------------------------------------------- reading

        public ToolOutcome ListProjects(JsonNode? args)
        {
            var projects = Store.ListProjects();
            if (projects.Count == 0)
            {
                return ToolOutcome.Ok($"No projects yet in {Store.RootDirectory}. Create one with the Clapper app or `clapper new`.");
            }

            var lines = projects.Select(p => $"{p.Id}  {p.Name}  ({p.TakeCount} take{(p.TakeCount == 1 ? string.Empty : "s")}, updated {p.UpdatedAt:yyyy-MM-dd HH:mm})");
            return ToolOutcome.Ok(string.Join('\n', lines));
        }

        public ToolOutcome GetProject(JsonNode? args)
        {
            var project = RequireProject(ToolArgs.GetString(args, "projectId"));
            var takes = Store.ListTakes(project.Id);
            var proposals = Store.ListProposals(project.Id);
            var stats = ProjectStats.Compute(takes, proposals);

            var payload = new JsonObject
            {
                ["id"] = project.Id,
                ["name"] = project.Name,
                ["createdAt"] = project.CreatedAt.ToString("O"),
                ["takes"] = new JsonArray(takes.Select(t => (JsonNode)(new JsonObject
                {
                    ["id"] = t.Id,
                    ["title"] = t.Title,
                    ["durationSeconds"] = t.DurationSeconds,
                    ["status"] = t.Status.ToString(),
                    ["hasVideo"] = !string.IsNullOrEmpty(t.VideoFile),
                    ["sourceWidth"] = t.SourceWidth,
                    ["sourceHeight"] = t.SourceHeight,
                })).ToArray()),
                ["stats"] = new JsonObject
                {
                    ["recordedSeconds"] = stats.RecordedSeconds,
                    ["proposed"] = stats.ProposedCount,
                    ["accepted"] = stats.AcceptedCount,
                    ["rejected"] = stats.RejectedCount,
                    ["estimatedSavedSeconds"] = stats.EstimatedSavedSeconds,
                },
            };

            return ToolOutcome.Ok(payload.ToJsonString());
        }

        public ToolOutcome GetTranscript(JsonNode? args)
        {
            var (project, take) = ResolveTake(args);
            var transcript = Store.LoadTranscript(project.Id, take.Id)
                ?? throw new ToolParameterException($"Take '{take.Id}' has no transcript yet.");

            var words = transcript.Words.Select(w => new JsonObject
            {
                ["start"] = w.Start,
                ["end"] = w.End,
                ["text"] = w.Text,
            });

            var payload = new JsonObject
            {
                ["projectId"] = project.Id,
                ["takeId"] = take.Id,
                ["language"] = transcript.Language,
                ["hasWordTimings"] = transcript.HasWordTimings,
                ["words"] = new JsonArray(words.ToArray()),
            };

            return ToolOutcome.Ok(payload.ToJsonString());
        }

        public ToolOutcome GetSentences(JsonNode? args)
        {
            var (project, take) = ResolveTake(args);
            var plan = Store.LoadPlan(project.Id).Where(e => e.TakeId == take.Id).ToList();
            var lines = ReadSentences(project, take).Select(s => string.Create(CultureInfo.InvariantCulture,
                $"{s.Number}. [{s.Start:0.0}-{s.End:0.0}s]{(s.Words.All(w => Sentences.IsCut(w, plan)) ? " (cut)" : string.Empty)} {s.Text}"));
            return ToolOutcome.Ok(string.Join('\n', lines));
        }

        public ToolOutcome GetEventLog(JsonNode? args)
        {
            var (project, take) = ResolveTake(args);
            var events = Store.LoadEvents(project.Id, take.Id);

            var kindFilter = ToolArgs.GetStringOrNull(args, "kind");
            if (kindFilter is not null && Enum.TryParse<EventKind>(kindFilter, ignoreCase: true, out var kind))
            {
                events = events.Where(e => e.Kind == kind).ToList();
            }

            var since = ToolArgs.GetDoubleOrNull(args, "since");
            if (since is { } s)
            {
                events = events.Where(e => e.T >= s).ToList();
            }

            var until = ToolArgs.GetDoubleOrNull(args, "until");
            if (until is { } u)
            {
                events = events.Where(e => e.T < u).ToList();
            }

            var lineList = events.Select(e =>
            {
                var parts = new List<string> { $"{e.T:0.0}s", e.Kind.ToString().ToLowerInvariant() };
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
                return string.Join(' ', parts);
            }).ToList();

            return ToolOutcome.Ok(lineList.Count == 0
                ? "No events in this range."
                : string.Join('\n', lineList));
        }

        public ToolOutcome ListProposals(JsonNode? args)
        {
            var project = RequireProject(ToolArgs.GetString(args, "projectId"));
            var statusFilter = ToolArgs.GetStringOrNull(args, "status");
            EditStatus? status = null;
            if (statusFilter is not null)
            {
                if (!Enum.TryParse<EditStatus>(statusFilter, ignoreCase: true, out var parsed))
                {
                    throw new ToolParameterException($"Unknown status '{statusFilter}'. Use proposed, accepted or rejected.");
                }

                status = parsed;
            }

            var proposals = Store.ListProposals(project.Id, status);
            if (proposals.Count == 0)
            {
                return ToolOutcome.Ok("No proposals.");
            }

            var lines = proposals
                .OrderByDescending(p => p.CreatedAt)
                .Select(p => $"{p.Id}  [{p.Status}]  {p.Kind}  {p.TakeId}  {p.Start:0.0}-{p.End:0.0}s  {p.Reason}");
            return ToolOutcome.Ok(string.Join('\n', lines));
        }

        // ------------------------------------------------------------- proposing

        public ToolOutcome ProposeCut(JsonNode? args)
        {
            var (project, take) = ResolveTake(args);
            var start = ToolArgs.GetDouble(args, "start");
            var end = ToolArgs.GetDouble(args, "end");
            var reason = ToolArgs.GetString(args, "reason");
            var proposal = SaveProposal(project, take, EditKind.Cut, start, end, reason);
            return ToolOutcome.Ok($"Proposed cut {proposal.Start:0.0}-{proposal.End:0.0}s in {take.Id}: {reason}. The user will see it as '{proposal.Id}' and decides.");
        }

        public ToolOutcome ProposeSpeedUp(JsonNode? args)
        {
            var (project, take) = ResolveTake(args);
            var start = ToolArgs.GetDouble(args, "start");
            var end = ToolArgs.GetDouble(args, "end");
            var speed = ToolArgs.GetDoubleOrNull(args, "speed") ?? 4.0;
            var reason = ToolArgs.GetString(args, "reason");

            if (speed <= 1.0 || speed > 16.0)
            {
                throw new ToolParameterException("Speed must be between 1 (exclusive) and 16.");
            }

            var proposal = SaveProposal(project, take, EditKind.SpeedUp, start, end, reason);
            proposal.Speed = speed;
            Store.SaveProposal(project.Id, proposal);
            return ToolOutcome.Ok($"Proposed {speed:0.#}x speed-up {proposal.Start:0.0}-{proposal.End:0.0}s: {reason}. Awaiting the user.");
        }

        public ToolOutcome ProposeZoom(JsonNode? args) => ProposeRegion(args, EditKind.Zoom);

        public ToolOutcome ProposeBlur(JsonNode? args) => ProposeRegion(args, EditKind.Blur);

        private ToolOutcome ProposeRegion(JsonNode? args, EditKind kind)
        {
            var (project, take) = ResolveTake(args);
            var start = ToolArgs.GetDouble(args, "start");
            var end = ToolArgs.GetDouble(args, "end");
            var region = new EditRegion(
                ToolArgs.GetDouble(args, "x"),
                ToolArgs.GetDouble(args, "y"),
                ToolArgs.GetDouble(args, "width"),
                ToolArgs.GetDouble(args, "height"));
            var reason = ToolArgs.GetString(args, "reason");

            if (region.Clamped() != region || region.Width <= 0 || region.Height <= 0)
            {
                throw new ToolParameterException("The region must lie inside the frame: x, y, width and height are fractions from 0 to 1, with x + width and y + height at most 1.");
            }

            var proposal = SaveProposal(project, take, kind, start, end, reason, p => p.Region = region);
            return ToolOutcome.Ok($"Proposed {kind.ToString().ToLowerInvariant()} {proposal.Start:0.0}-{proposal.End:0.0}s: {reason}. Awaiting the user.");
        }

        public ToolOutcome ProposeCamera(JsonNode? args)
        {
            var (project, take) = ResolveTake(args);
            if (string.IsNullOrEmpty(take.CameraFile))
            {
                throw new ToolParameterException($"Take '{take.Id}' was recorded without a camera.");
            }

            var reason = ToolArgs.GetString(args, "reason");
            var (look, region) = Explain(() => CameraPlaces.Parse(
                ToolArgs.GetString(args, "place"), ToolArgs.GetDoubleOrNull(args, "size"), take.SourceWidth, take.SourceHeight));
            var proposal = SaveProposal(project, take, EditKind.Camera, ToolArgs.GetDouble(args, "start"), ToolArgs.GetDouble(args, "end"), reason,
                p => (p.Camera, p.Region) = (look, region));
            return ToolOutcome.Ok($"Proposed camera {proposal.Start:0.0}-{proposal.End:0.0}s: {reason}. Awaiting the user.");
        }

        public ToolOutcome ProposeSentenceCuts(JsonNode? args)
        {
            var (project, take) = ResolveTake(args);
            var reason = ToolArgs.GetString(args, "reason");
            var change = Explain(() => Sentences.Cut(
                ReadSentences(project, take), Sentences.ParseNumbers(ToolArgs.GetString(args, "sentences")),
                Store.ListProposals(project.Id), take.Id, take.DurationSeconds));
            foreach (var cut in change.Saved)
            {
                SaveProposal(project, take, EditKind.Cut, cut.Start, cut.End, $"{reason} {cut.Reason}");
            }

            return ToolOutcome.Ok(change.IsEmpty
                ? "These sentences are cut already."
                : $"Proposed {change.Saved.Count} cut(s): {reason}. Awaiting the user.");
        }

        public ToolOutcome FindSlides(JsonNode? args)
        {
            var (project, take) = ResolveTake(args);
            var chapters = Explain(() => new SlideChapters(new ProcessRunner(), Exporter.FfmpegPath).Suggest(Store, project.Id, take));
            return ToolOutcome.Ok(chapters.Count == 0
                ? "No new slides found."
                : $"Proposed {chapters.Count} chapters. Awaiting the user.\n" + string.Join('\n', chapters.Select(c =>
                    string.Create(CultureInfo.InvariantCulture, $"{c.Id} {c.Start:0.0}s {c.Text}"))));
        }

        public ToolOutcome CorrectTranscript(JsonNode? args)
        {
            var (project, take) = ResolveTake(args);
            var transcript = ReadTranscript(project, take);
            if (ToolArgs.GetStringOrNull(args, "wrong") is { } wrong && ToolArgs.GetStringOrNull(args, "right") is { } right)
            {
                var (everywhere, count) = Explain(() => Corrections.Everywhere(transcript, new Misheard(wrong, right)));
                if (count > 0)
                {
                    Store.SaveTranscript(project.Id, take.Id, everywhere);
                    KnownWords.Learn(Store, project.Id, new Misheard(wrong, right));
                }

                return ToolOutcome.Ok($"Corrected \"{wrong}\" to \"{right}\" in {count} place(s).");
            }

            if (ToolArgs.GetDoubleOrNull(args, "sentence") is not { } number || ToolArgs.GetStringOrNull(args, "text") is not { } text)
            {
                throw new ToolParameterException("Give sentence and text, or wrong and right.");
            }

            var corrected = Explain(() => Corrections.Sentence(transcript, (int)number, text));
            Store.SaveTranscript(project.Id, take.Id, corrected);
            KnownWords.Learn(Store, project.Id, Corrections.Find(Sentences.Split(transcript)[(int)number - 1].Text, text));
            return ToolOutcome.Ok($"Corrected sentence {(int)number}. Read get_sentences again before the next one; the numbers can move.");
        }

        private IReadOnlyList<Sentence> ReadSentences(Project project, TakeMeta take) => Sentences.Split(ReadTranscript(project, take));

        private Transcript ReadTranscript(Project project, TakeMeta take) =>
            Store.LoadTranscript(project.Id, take.Id)
                ?? throw new ToolParameterException($"Take '{take.Id}' has no transcript yet. Run transcribe first.");

        /// <summary>A wrong value from the agent comes back as an explanation it can act on.</summary>
        private static T Explain<T>(Func<T> read)
        {
            try
            {
                return read();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                throw new ToolParameterException(ex.Message);
            }
        }

        public ToolOutcome ProposeChapter(JsonNode? args)
        {
            var (project, take) = ResolveTake(args);
            var at = ToolArgs.GetDouble(args, "at");
            var title = ToolArgs.GetString(args, "title");

            SaveProposal(project, take, EditKind.Chapter, at, at, $"chapter: {title}", p => p.Text = title);
            return ToolOutcome.Ok($"Proposed chapter \"{title}\" at {at:0.0}s. Awaiting the user.");
        }

        public ToolOutcome ProposeTitle(JsonNode? args)
        {
            var (project, take) = ResolveTake(args);
            var start = ToolArgs.GetDouble(args, "start");
            var end = ToolArgs.GetDouble(args, "end");
            var text = ToolArgs.GetString(args, "text").Trim();
            var reason = ToolArgs.GetStringOrNull(args, "reason") ?? $"title: {text}";

            if (text.Length == 0)
            {
                throw new ToolParameterException("Title text must not be empty.");
            }

            if (end <= start)
            {
                throw new ToolParameterException("End must be after start.");
            }

            SaveProposal(project, take, EditKind.Title, start, end, reason, p => p.Text = text);
            return ToolOutcome.Ok($"Proposed title \"{text}\" over {start:0.0}-{end:0.0}s: {reason}. Awaiting the user.");
        }

        public ToolOutcome AcceptProposal(JsonNode? args)
        {
            var project = RequireProject(ToolArgs.GetString(args, "projectId"));
            var proposalId = ToolArgs.GetString(args, "proposalId");
            var proposal = Store.LoadProposal(project.Id, proposalId)
                ?? throw new ToolParameterException($"Proposal '{proposalId}' not found.");

            if (proposal.Status == EditStatus.Accepted)
            {
                return ToolOutcome.Ok($"Proposal '{proposalId}' is already accepted.");
            }

            Store.SetProposalStatus(project.Id, proposalId, EditStatus.Accepted);
            return ToolOutcome.Ok($"Accepted '{proposalId}' ({proposal.Kind}: {proposal.Reason}). It is now part of the render plan.");
        }

        public ToolOutcome RejectProposal(JsonNode? args)
        {
            var project = RequireProject(ToolArgs.GetString(args, "projectId"));
            var proposalId = ToolArgs.GetString(args, "proposalId");
            if (Store.LoadProposal(project.Id, proposalId) is null)
            {
                throw new ToolParameterException($"Proposal '{proposalId}' not found.");
            }

            Store.SetProposalStatus(project.Id, proposalId, EditStatus.Rejected);
            return ToolOutcome.Ok($"Rejected '{proposalId}'. It will never be rendered.");
        }

        // ------------------------------------------------------------- rough cut

        public ToolOutcome RoughCut(JsonNode? args)
        {
            var (project, take) = ResolveTake(args);

            var proposals = RoughCutEngine.Run(Store, project.Id, take);
            var hasTranscript = Store.LoadTranscript(project.Id, take.Id) is not null;

            var autoApprove = ToolArgs.GetFlag(args, "autoApprove");
            var accepted = 0;
            if (autoApprove)
            {
                foreach (var proposal in proposals)
                {
                    Store.SetProposalStatus(project.Id, proposal.Id, EditStatus.Accepted);
                    accepted++;
                }
            }

            var savedSeconds = ProjectStats.SavedSeconds(proposals);

            var lines = new List<string>
            {
                string.Format(CultureInfo.InvariantCulture,
                    "Rough cut found {0} proposal{1} and would save about {2:0.0}s.",
                    proposals.Count, proposals.Count == 1 ? string.Empty : "s", savedSeconds),
            };
            foreach (var proposal in proposals)
            {
                lines.Add(string.Format(CultureInfo.InvariantCulture,
                    "- {0}: {1} {2:0.0}-{3:0.0}s — {4}",
                    proposal.Id, proposal.Kind, proposal.Start, proposal.End, proposal.Reason));
            }

            if (autoApprove)
            {
                lines.Add(string.Format(CultureInfo.InvariantCulture, "All {0} accepted as the user requested.", accepted));
            }
            else
            {
                lines.Add("The user reviews each one in the Clapper app; nothing changes until they accept.");
            }

            if (!hasTranscript)
            {
                lines.Add("Note: this take has no transcript — only event-based proposals were possible. Ask the user to transcribe it for the full pass.");
            }

            return ToolOutcome.Ok(string.Join('\n', lines));
        }

        public ToolOutcome FlagRetake(JsonNode? args)
        {
            var (project, take) = ResolveTake(args);
            var time = ToolArgs.GetDouble(args, "time");
            var phase = ToolArgs.GetString(args, "phase").ToLowerInvariant();
            if (phase is not ("start" or "end"))
            {
                throw new ToolParameterException("Phase must be \"start\" or \"end\".");
            }

            var writer = Store.OpenEventLog(project.Id, take.Id);
            writer.Append(new EventRecord { T = time, Kind = EventKind.Marker, Label = "retake", Text = phase });
            return ToolOutcome.Ok($"Flagged retake {phase} at {time:0.0}s in {take.Id}. Run rough_cut to get the cut proposal.");
        }

        public ToolOutcome LogEvent(JsonNode? args)
        {
            var (project, take) = ResolveTake(args);

            var kindText = ToolArgs.GetString(args, "kind");
            if (!Enum.TryParse<EventKind>(kindText, ignoreCase: true, out var kind))
            {
                throw new ToolParameterException($"Unknown event kind '{kindText}'. Use command, focus, typing, click, marker or note.");
            }

            var time = ToolArgs.GetDoubleOrNull(args, "time")
                ?? Math.Max(0, DateTimeOffset.UtcNow.Subtract(take.StartedAt).TotalSeconds);

            var record = new EventRecord
            {
                T = Math.Round(time, 3),
                At = ToolArgs.GetDoubleOrNull(args, "time") is null ? DateTimeOffset.UtcNow : null,
                Kind = kind,
                Command = ToolArgs.GetStringOrNull(args, "command"),
                ExitCode = ToolArgs.GetDoubleOrNull(args, "exitCode") is { } exit ? (int)exit : null,
                DurationMs = ToolArgs.GetDoubleOrNull(args, "durationMs") is { } duration ? (long)duration : null,
                App = ToolArgs.GetStringOrNull(args, "app"),
                WindowTitle = ToolArgs.GetStringOrNull(args, "window"),
                File = ToolArgs.GetStringOrNull(args, "file"),
                Line = ToolArgs.GetDoubleOrNull(args, "line") is { } line ? (int)line : null,
                CharCount = ToolArgs.GetDoubleOrNull(args, "charCount") is { } chars ? (int)chars : null,
                Count = ToolArgs.GetDoubleOrNull(args, "count") is { } count ? (int)count : null,
                Label = ToolArgs.GetStringOrNull(args, "label"),
                Text = ToolArgs.GetStringOrNull(args, "text"),
            };

            Store.OpenEventLog(project.Id, take.Id).Append(record); // masks secrets on the way to disk

            var chapterHint = kind == EventKind.Marker && string.Equals(record.Label, "chapter", StringComparison.OrdinalIgnoreCase)
                ? " Run rough_cut to get the chapter proposal, or accept it directly."
                : string.Empty;
            return ToolOutcome.Ok($"Logged {kind.ToString().ToLowerInvariant()} event at {record.T:0.0}s in {take.Id}. Secrets are masked.{chapterHint}");
        }

        // ------------------------------------------------------------- exporting

        public ToolOutcome GetStats(JsonNode? args)
        {
            var project = RequireProject(ToolArgs.GetString(args, "projectId"));
            var takes = Store.ListTakes(project.Id);
            var stats = ProjectStats.Compute(takes, Store.ListProposals(project.Id));
            return ToolOutcome.Ok(new JsonObject
            {
                ["takes"] = stats.TakeCount,
                ["recordedSeconds"] = stats.RecordedSeconds,
                ["proposed"] = stats.ProposedCount,
                ["accepted"] = stats.AcceptedCount,
                ["rejected"] = stats.RejectedCount,
                ["cutSeconds"] = stats.CutSeconds,
                ["speedUpSavingsSeconds"] = stats.SpeedUpSavingsSeconds,
                ["estimatedSavedSeconds"] = stats.EstimatedSavedSeconds,
            }.ToJsonString());
        }

        public static ToolOutcome ListExportProfiles(JsonNode? args)
        {
            var lines = ExportProfile.All.Select(p => $"{p.Id}: {p.DisplayName} — {p.Description}");
            return ToolOutcome.Ok(string.Join('\n', lines));
        }

        public ToolOutcome ExportVideo(JsonNode? args)
        {
            var takeIds = ToolArgs.GetStringListOrNull(args, "takeIds");
            var (project, take) = takeIds is null ? ResolveTake(args) : (ResolveTakes(args, takeIds), null);

            var profilesText = ToolArgs.GetStringOrNull(args, "profiles");
            var profiles = profilesText is not null
                ? profilesText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(ExportProfile.FromId)
                    .ToList()
                : [ExportProfile.FromId(ToolArgs.GetStringOrNull(args, "profile") ?? "youtube")];

            var exportOptions = new ExportOptions
            {
                Camera = ToolArgs.GetChoice(args, "camera", CameraPosition.BottomRight),
                Captions = ToolArgs.GetChoice(args, "captions", CaptionMode.Off),
                Background = ToolArgs.GetChoice(args, "background", FrameBackground.Solid),
                CleanVoice = ToolArgs.GetFlag(args, "cleanVoice"),
            };
            var service = new ExportService(Exporter);
            var lines = new List<string>();
            var failed = false;

            foreach (var profile in profiles)
            {
                var outputPath = profiles.Count == 1 ? ToolArgs.GetStringOrNull(args, "outputPath") : null;

                ExportResult result;
                try
                {
                    result = take is null
                        ? service.ExportJoined(Store, project.Id, takeIds, profile, outputPath, exportOptions)
                        : service.Export(Store, project.Id, take.Id, profile, outputPath, exportOptions);
                }
                catch (InvalidOperationException ex)
                {
                    return ToolOutcome.Fail(ex.Message);
                }

                foreach (var warning in result.Warnings)
                {
                    lines.Add($"warning: {warning}");
                }

                if (result.Success)
                {
                    lines.Add($"Exported {result.SegmentCount} segment(s) to {result.OutputPath} as {profile.DisplayName} ({result.OutputDurationSeconds:0.0}s).");
                }
                else
                {
                    failed = true;
                    lines.Add($"Export as {profile.DisplayName} failed: {result.Error}");
                }
            }

            return failed ? ToolOutcome.Fail(string.Join('\n', lines)) : ToolOutcome.Ok(string.Join('\n', lines));
        }

        public ToolOutcome GetFrame(JsonNode? args)
        {
            var (project, take) = ResolveTake(args);
            var videoPath = ExportService.ResolveVideoPath(Store, project, take);
            var time = ToolArgs.GetDouble(args, "time");
            var outputPath = ToolArgs.GetStringOrNull(args, "outputPath")
                ?? Path.Combine(Path.GetDirectoryName(videoPath)!, string.Create(CultureInfo.InvariantCulture, $"frame-{time:0.0}s.png"));

            var result = Exporter.ExtractFrame(videoPath, time, outputPath);
            if (!result.Success)
            {
                return ToolOutcome.Fail($"ffmpeg failed (exit {result.ExitCode}): {Trim(result.StdErr)}");
            }

            return File.Exists(outputPath)
                ? new ToolOutcome(string.Create(CultureInfo.InvariantCulture, $"Frame at {time:0.0}s saved to {outputPath}."), ImagePath: outputPath)
                : ToolOutcome.Fail(string.Create(CultureInfo.InvariantCulture, $"There is no frame at {time:0.0}s; the take is {take.DurationSeconds:0.0}s long."));
        }

        public ToolOutcome GetCaptions(JsonNode? args)
        {
            var (project, take) = ResolveTake(args);
            var cues = ExportService.PreviewCaptions(Store, project.Id, take.Id);
            return cues.Count == 0
                ? ToolOutcome.Fail($"Take '{take.Id}' has no transcript yet. Run transcribe first.")
                : ToolOutcome.Ok(CaptionBuilder.ToSrt(cues));
        }

        public ToolOutcome WriteHandout(JsonNode? args)
        {
            var takeIds = ToolArgs.GetStringListOrNull(args, "takeIds");
            var (project, take) = takeIds is null ? ResolveTake(args) : (ResolveTakes(args, takeIds), null);
            var result = Explain(() => new HandoutService(Exporter).Write(Store, project.Id, take is null ? takeIds : [take.Id]));
            return ToolOutcome.Ok(string.Join('\n',
                result.Warnings.Select(w => $"warning: {w}").Append($"Handout with {result.SectionCount} picture(s): {result.OutputPath}")));
        }

        public ToolOutcome Transcribe(JsonNode? args)
        {
            var (project, take) = ResolveTake(args);
            KnownWords.Add(Store, project.Id, KnownWords.Parse(ToolArgs.GetStringOrNull(args, "words")));
            var transcript = new TranscriptionService(new ProcessRunner(), Exporter.FfmpegPath).Transcribe(
                Store, project.Id, take.Id, new TranscriptionOptions { Language = ToolArgs.GetStringOrNull(args, "language") ?? "auto" });
            return ToolOutcome.Ok($"Transcribed {transcript.Words.Count} words (language: {transcript.Language}). Read them with get_transcript, or run rough_cut.");
        }

        public ToolOutcome CreateProject(JsonNode? args)
        {
            var project = Store.CreateProject(ToolArgs.GetString(args, "name"));
            return ToolOutcome.Ok($"Created project {project.Id}.");
        }

        public ToolOutcome ImportVideo(JsonNode? args)
        {
            var project = RequireProject(ToolArgs.GetString(args, "projectId"));
            var take = TakeImporter.Import(Store, Exporter, project.Id,
                ToolArgs.GetString(args, "videoPath"), ToolArgs.GetStringOrNull(args, "title"), ToolArgs.GetStringOrNull(args, "cameraPath"));
            return ToolOutcome.Ok(string.Create(CultureInfo.InvariantCulture,
                $"Imported as {take.Id}: {take.DurationSeconds:0.0}s at {take.SourceWidth}x{take.SourceHeight}."));
        }

        // ------------------------------------------------------------- helpers

        private Project RequireProject(string projectId) =>
            Store.LoadProject(projectId)
                ?? throw new ToolParameterException($"Project '{projectId}' not found. Use list_projects for the ids.");

        private (Project Project, TakeMeta Take) ResolveTake(JsonNode? args)
        {
            var project = RequireProject(ToolArgs.GetString(args, "projectId"));
            var takeId = ToolArgs.GetStringOrNull(args, "takeId");
            var takes = Store.ListTakes(project.Id);

            if (takeId is not null)
            {
                var take = takes.FirstOrDefault(t => string.Equals(t.Id, takeId, StringComparison.Ordinal))
                    ?? throw new ToolParameterException($"Take '{takeId}' not found in project '{project.Id}'.");
                return (project, take);
            }

            return takes.Count switch
            {
                1 => (project, takes[0]),
                0 => throw new ToolParameterException($"Project '{project.Id}' has no takes yet."),
                _ => throw new ToolParameterException($"Project '{project.Id}' has {takes.Count} takes: {string.Join(", ", takes.Select(t => t.Id))}. Pass takeId."),
            };
        }

        /// <summary>Checks a list of takes before anything is rendered.</summary>
        private Project ResolveTakes(JsonNode? args, IReadOnlyList<string> takeIds)
        {
            var project = RequireProject(ToolArgs.GetString(args, "projectId"));
            if (ToolArgs.GetStringOrNull(args, "takeId") is not null)
            {
                throw new ToolParameterException("Pass takeId or takeIds, not both.");
            }

            var known = Store.ListTakes(project.Id).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
            return takeIds.FirstOrDefault(id => !known.Contains(id)) is { } unknown
                ? throw new ToolParameterException($"Take '{unknown}' not found in project '{project.Id}'.")
                : project;
        }

        private EditProposal SaveProposal(Project project, TakeMeta take, EditKind kind, double start, double end, string reason, Action<EditProposal>? complete = null)
        {
            if (start < 0 || (take.DurationSeconds > 0 && start > take.DurationSeconds))
            {
                throw new ToolParameterException(string.Create(CultureInfo.InvariantCulture,
                    $"{start:0.0}s is outside the take, which is {take.DurationSeconds:0.0}s long."));
            }

            // Chapters are points in time (start == end is correct); everything else is a range.
            if (kind != EditKind.Chapter && end <= start)
            {
                throw new ToolParameterException("End must be after start.");
            }

            var proposal = new EditProposal
            {
                Id = $"agent-{Guid.NewGuid().ToString("N")[..12]}",
                TakeId = take.Id,
                Kind = kind,
                Start = Math.Round(Math.Max(0, start), 3),
                End = Math.Round(Math.Max(0, end), 3),
                Reason = reason,
                ProposedBy = "agent",
                Status = EditStatus.Proposed,
            };

            complete?.Invoke(proposal);
            Store.SaveProposal(project.Id, proposal);
            return proposal;
        }

        private static string Trim(string text)
        {
            var trimmed = text.Trim();
            return trimmed.Length <= 400 ? trimmed : trimmed[..400] + "...";
        }
    }
}
