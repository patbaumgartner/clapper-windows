using System.Diagnostics;
using System.Runtime.InteropServices;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Export;
using PatBaumgartner.Clapper.Core.Runtime;
using Xunit;

namespace PatBaumgartner.Clapper.Cli.Tests;

/// <summary>
/// End-to-end tests that run the real CLI, including the demo pipeline with real ffmpeg.
/// Tests that need ffmpeg are reported as <em>skipped</em> (visible in the test report) when
/// ffmpeg is not installed — never as a silent pass. CI installs ffmpeg on every runner, so
/// the real renders always run there.
/// </summary>
public class CliEndToEndTests : IDisposable
{
    private static readonly Lazy<bool> FfmpegAvailable = new(DetectFfmpeg);

    private readonly string _root;

    public CliEndToEndTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "clapper-cli-tests-" + Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    private static bool DetectFfmpeg()
    {
        var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "ffmpeg.exe" : "ffmpeg",
                Arguments = "-version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            },
        };

        try
        {
            process.Start();
            process.WaitForExit(5000);
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private (int ExitCode, string StdOut, string StdErr) RunCli(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exitCode = CliApp.Run([.. args, "--root", _root], stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    private static (double DurationSeconds, int Width, int Height, bool HasVideo, bool HasAudio) ProbeMedia(string path)
    {
        var exporter = new Clapper.Core.Export.FfmpegExporter(new Clapper.Core.Runtime.ProcessRunner());
        var info = exporter.Probe(path);
        return (info.DurationSeconds ?? -1, info.Width, info.Height, info.Width > 0, info.HasAudio);
    }

    [Fact]
    public void Setup_explains_itself_when_it_does_not_know_a_name()
    {
        var (exitCode, _, stdErr) = RunCli("setup", "photoshop");

        Assert.Equal(1, exitCode);
        Assert.Contains("clapper setup [ffmpeg] [whisper]", stdErr);
    }

    [Fact]
    public void New_then_list_then_info_tells_the_story()
    {
        var created = RunCli("new", "My First Video");
        Assert.Equal(0, created.ExitCode);
        Assert.Contains("Created project", created.StdOut);

        var projectId = ProjectIdFrom(created.StdOut);

        var listed = RunCli("list");
        Assert.Equal(0, listed.ExitCode);
        Assert.Contains("My First Video", listed.StdOut);

        var info = RunCli("info", projectId);
        Assert.Equal(0, info.ExitCode);
        Assert.Contains("My First Video", info.StdOut);
        Assert.Contains("Takes:   0", info.StdOut);
    }

    /// <summary>Extracts the project id from "Created project &lt;id&gt;" output.</summary>
    private static string ProjectIdFrom(string stdout) =>
        stdout.Split('\n')[0].Split(' ', 3)[2].Trim();

    [Fact]
    public void Log_masks_secrets_before_they_reach_disk()
    {
        var created = RunCli("new", "Secret Check");
        var projectId = ProjectIdFrom(created.StdOut);

        // A take is needed to log events; create one through the store-level API via a second command path.
        var store = new Clapper.Core.Storage.ProjectStore(_root);
        var project = store.LoadProject(projectId)!;
        var take = store.CreateTake(project.Id, "Take 1");

        var logged = RunCli("log", projectId, "--take", take.Id, "--kind", "command",
            "--command", "deploy --token=" + "ghp_" + "abcdefghij1234567890abcdefghij", "--exit", "0");
        Assert.Equal(0, logged.ExitCode);

        var events = store.LoadEvents(project.Id, take.Id);
        var record = Assert.Single(events);
        Assert.DoesNotContain("abcdefghij1234567890", record.Command!);
        Assert.Contains("[redacted]", record.Command!);
    }

    [SkippableFact]
    public void Demo_runs_the_whole_pipeline_and_produces_a_real_mp4()
    {
        Skip.If(!FfmpegAvailable.Value, "ffmpeg is not on PATH — install it to run the real render (CI always has it).");

        var result = RunCli("demo");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Rough cut proposed 4 edits", result.StdOut);
        Assert.Contains("restart", result.StdOut);
        Assert.Contains("filler word", result.StdOut);
        Assert.Contains("sped up", result.StdOut);
        Assert.Contains("dead air", result.StdOut);

        // The 40s synthetic take must have become ~14.3s after the accepted edits.
        Assert.Contains("became 14.3s", result.StdOut);

        var exportPath = Directory
            .EnumerateFiles(Path.Combine(_root, "projects"), "demo-rough-cut.mp4", SearchOption.AllDirectories)
            .Single();
        Assert.True(new FileInfo(exportPath).Length > 10_000, "exported file should have real content");

        // Verify the rendered file with ffprobe: right resolution, real duration, video+audio streams.
        var probe = ProbeMedia(exportPath);
        Assert.Equal(1920, probe.Width);
        Assert.Equal(1080, probe.Height);
        Assert.True(probe.HasVideo);
        Assert.True(probe.HasAudio);
        Assert.InRange(probe.DurationSeconds, 13.5, 15.5); // the 40s take became ~14.3s

        // The secret in the demo event log must be masked on disk.
        var eventsPath = Directory
            .EnumerateFiles(Path.Combine(_root, "projects"), "events.jsonl", SearchOption.AllDirectories)
            .Single();
        var raw = File.ReadAllText(eventsPath);
        Assert.DoesNotContain("sk-demo-", raw);
        Assert.Contains("[redacted]", raw);
    }

    [Fact]
    public void Ingest_folds_staged_events_into_the_log_masked_and_readable()
    {
        var stagingDir = Path.Combine(_root, "staging");
        Directory.CreateDirectory(stagingDir);
        Environment.SetEnvironmentVariable("CLAPPER_STAGING_DIR", stagingDir);
        try
        {
            var created = RunCli("new", "Ingest Check");
            var projectId = ProjectIdFrom(created.StdOut);

            var store = new Clapper.Core.Storage.ProjectStore(_root);
            var project = store.LoadProject(projectId)!;
            var take = store.CreateTake(project.Id, "Take 1");

            // A staged event from the shell hook, with a secret in the command line.
            var secret = "ghp_" + "ABCDEFGHIJ1234567890abcdefghij";
            var at = take.StartedAt.AddSeconds(5).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", System.Globalization.CultureInfo.InvariantCulture);
            File.WriteAllText(Path.Combine(stagingDir, "clapper-events.jsonl"),
                $"{{\"at\":\"{at}\",\"kind\":\"command\",\"command\":\"git push --token={secret}\",\"durationMs\":1200,\"exitCode\":0}}");

            var ingested = RunCli("ingest", projectId, "--take", take.Id);
            Assert.Equal(0, ingested.ExitCode);
            Assert.Contains("Ingested 1 event(s)", ingested.StdOut);

            // The event is readable through the store (camelCase round-trip works).
            var events = store.LoadEvents(project.Id, take.Id);
            var record = Assert.Single(events);
            Assert.Equal(Clapper.Core.Domain.EventKind.Command, record.Kind);
            Assert.Equal(5.0, record.T, 1); // ~5s after the take started
            Assert.Equal(1200, record.DurationMs);
            Assert.Equal(0, record.ExitCode);

            // The secret never reached disk, in any casing.
            Assert.DoesNotContain("ABCDEFGHIJ1234567890", record.Command!);
            Assert.Contains("[redacted]", record.Command!);
            var raw = File.ReadAllText(store.EventsPath(project.Id, take.Id));
            Assert.DoesNotContain("\"Kind\":", raw); // PascalCase property names would mean a broken round-trip
            Assert.Contains("\"kind\":\"command\"", raw); // the canonical camelCase JSONL shape
            Assert.DoesNotContain(secret, raw);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CLAPPER_STAGING_DIR", null);
        }
    }

    [Fact]
    public void Ingest_is_idempotent_but_keeps_legitimate_command_repeats()
    {
        var stagingDir = Path.Combine(_root, "staging");
        Directory.CreateDirectory(stagingDir);
        Environment.SetEnvironmentVariable("CLAPPER_STAGING_DIR", stagingDir);
        try
        {
            var created = RunCli("new", "Ingest Dedup");
            var projectId = ProjectIdFrom(created.StdOut);

            var store = new Clapper.Core.Storage.ProjectStore(_root);
            var project = store.LoadProject(projectId)!;
            var take = store.CreateTake(project.Id, "Take 1");

            var stagingPath = Path.Combine(stagingDir, "clapper-events.jsonl");
            var first = take.StartedAt.AddSeconds(2).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", System.Globalization.CultureInfo.InvariantCulture);
            var second = take.StartedAt.AddSeconds(30).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", System.Globalization.CultureInfo.InvariantCulture);
            File.WriteAllText(stagingPath,
                $"{{\"at\":\"{first}\",\"kind\":\"command\",\"command\":\"./mvnw test\",\"durationMs\":8000,\"exitCode\":0}}\n" +
                $"{{\"at\":\"{second}\",\"kind\":\"command\",\"command\":\"./mvnw test\",\"durationMs\":7000,\"exitCode\":0}}\n");

            var firstRun = RunCli("ingest", projectId, "--take", take.Id);
            Assert.Contains("Ingested 2 event(s)", firstRun.StdOut);

            // Running ingest again changes nothing: the same staged events are already in the log.
            var secondRun = RunCli("ingest", projectId, "--take", take.Id);
            Assert.Contains("Ingested 0 event(s)", secondRun.StdOut);

            var events = store.LoadEvents(project.Id, take.Id);
            Assert.Equal(2, events.Count); // the same command at a different time is kept, not deduped
            Assert.All(events, e => Assert.Equal("./mvnw test", e.Command));
        }
        finally
        {
            Environment.SetEnvironmentVariable("CLAPPER_STAGING_DIR", null);
        }
    }

    /// <summary>A lecture on disk, without a real video: editing needs none.</summary>
    private (Core.Storage.ProjectStore Store, string ProjectId) SeedLecture()
    {
        var store = new Core.Storage.ProjectStore(_root);
        var project = store.CreateProject("Lecture");
        var take = store.CreateTake(project.Id, "Week 1");
        (take.DurationSeconds, take.SourceWidth, take.SourceHeight, take.CameraFile) = (60, 1920, 1080, "camera.mp4");
        store.SaveTake(project.Id, take);
        SeedTranscript(store, project.Id, take.Id,
            (1, 2, "Welcome."), (3, 4, "I"), (4, 5, "lost"), (5, 6, "it."), (7, 8, "Scrum"), (8, 9, "works."));
        return (store, project.Id);
    }

    [Fact]
    public void Whole_sentences_are_cut_and_brought_back_by_number()
    {
        var (store, projectId) = SeedLecture();

        Assert.Contains(RunCli("sentences", projectId).StdOut.Split('\n'), line => line.TrimStart().StartsWith("2 ", StringComparison.Ordinal) && line.Contains("0:03  I lost it."));
        Assert.Equal(0, RunCli("cut", projectId, "--sentences", "2-3").ExitCode);
        Assert.Contains("x", RunCli("sentences", projectId).StdOut.Split('\n')[1][..7]);
        Assert.Equal(0, RunCli("cut", projectId, "--sentences", "3", "--restore").ExitCode);

        var cut = Assert.Single(store.LoadPlan(projectId));
        Assert.Equal((2.9, 6.9), (cut.Start, cut.End));
        Assert.Contains("There is no sentence 9", RunCli("cut", projectId, "--sentences", "9").StdErr);
        Assert.Contains("is not a sentence number", RunCli("cut", projectId, "--sentences", "2-x").StdErr);
        Assert.Contains("inside the take", RunCli("cut", projectId, "--from", "2:00", "--to", "2:10").StdErr);
    }

    [Fact]
    public void Misheard_words_are_put_right()
    {
        var (store, projectId) = SeedLecture();

        Assert.Equal(0, RunCli("correct", projectId, "--sentence", "2", "--text", "I lost my notes.").ExitCode);
        Assert.Contains("Corrected 1 time.", RunCli("correct", projectId, "--replace", "scrum", "--with", "Kanban").StdOut);
        Assert.Contains("is nowhere", RunCli("correct", projectId, "--replace", "scrum", "--with", "Kanban").StdOut);

        Assert.Equal("Welcome. I lost my notes. Kanban works.", string.Join(' ', store.LoadTranscript(projectId, store.ListTakes(projectId)[0].Id)!.Words.Select(w => w.Text)));
        Assert.Equal("Kanban", RunCli("words", projectId).StdOut.Trim());
        Assert.Equal("Kanban, Spring Boot", RunCli("words", projectId, "--add", "Spring Boot").StdOut.Trim());
        Assert.Equal("Spring Boot", RunCli("words", projectId, "--remove", "kanban").StdOut.Trim());
        Assert.Contains("There is no sentence 9", RunCli("correct", projectId, "--sentence", "9", "--text", "x").StdErr);
        Assert.Contains("Usage: clapper correct", RunCli("correct", projectId, "--sentence", "2").StdErr);
    }

    [Fact]
    public void The_camera_is_placed_from_a_moment_on()
    {
        var (store, projectId) = SeedLecture();

        Assert.Equal(0, RunCli("camera", projectId, "--place", "full").ExitCode);
        Assert.Equal(0, RunCli("camera", projectId, "--at", "0:20", "--place", "bottom-left", "--size", "0.4").ExitCode);

        var plan = store.LoadPlan(projectId).OrderBy(e => e.Start).ToList();
        Assert.Equal([(0, 20, CameraLook.Full), (20, 60, CameraLook.Bubble)], plan.Select(e => (e.Start, e.End, e.Camera!.Value)));
        Assert.Equal(0.4, plan[1].Region!.Value.Height, 0.001);
        Assert.Contains("is not a place", RunCli("camera", projectId, "--place", "somewhere").StdErr);
        Assert.Contains("needs a time", RunCli("camera", projectId, "--at", "soon", "--place", "full").StdErr);
        Assert.Contains("inside the take", RunCli("camera", projectId, "--at", "2:00", "--place", "full").StdErr);
    }

    [Fact]
    public void Unknown_command_explains_itself()
    {
        var result = RunCli("frobnicate");
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Unknown command 'frobnicate'", result.StdErr);
        Assert.Contains("Usage: clapper", result.StdErr);
    }

    [Fact]
    public void Options_parses_values_flags_and_equals()
    {
        var options = Options.Parse(["positional", "--key", "value", "--flag", "--other=42"]);

        Assert.Equal(["positional"], options.Positional);
        Assert.Equal("value", options.Value("key"));
        Assert.True(options.Has("flag"));
        Assert.Null(options.Value("flag"));
        Assert.Equal("42", options.Value("other"));
    }

    // ---------------------------------------------------------------- helpers for video-backed tests

    private static bool Ffmpeg => FfmpegAvailable.Value;

    /// <summary>
    /// Seeds a project with one take whose video is a real synthesized file, so export/chapter/frame
    /// tests run against actual media rather than mocks.
    /// </summary>
    private (string ProjectId, TakeMeta Take) SeedProjectWithVideo(double durationSeconds, string name = "Video project")
    {
        var created = RunCli("new", name);
        Assert.Equal(0, created.ExitCode);
        var projectId = ProjectIdFrom(created.StdOut);

        var store = new Clapper.Core.Storage.ProjectStore(_root);
        var project = store.LoadProject(projectId)!;
        var take = store.CreateTake(project.Id, "Take 1");

        var takeDirectory = store.TakeDirectory(project.Id, take.Id);
        Directory.CreateDirectory(takeDirectory);
        var videoPath = Path.Combine(takeDirectory, "video.mp4");

        var synth = new ProcessRunner().Run("ffmpeg",
        [
            "-y", "-v", "error",
            "-f", "lavfi", "-i", $"testsrc2=size=640x360:rate=30:duration={durationSeconds:0}",
            "-f", "lavfi", "-i", $"sine=frequency=440:sample_rate=44100:duration={durationSeconds:0}",
            "-c:v", "libx264", "-preset", "ultrafast", "-crf", "28", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-shortest",
            videoPath,
        ], timeout: TimeSpan.FromMinutes(5));
        Assert.True(synth.Success, $"video synthesis failed: {synth.StdErr}");

        var exporter = new FfmpegExporter(new ProcessRunner());
        var source = exporter.Probe(videoPath);

        take.VideoFile = "video.mp4";
        take.DurationSeconds = source.DurationSeconds ?? durationSeconds;
        take.SourceWidth = source.Width;
        take.SourceHeight = source.Height;
        take.HasAudio = source.HasAudio;
        store.SaveTake(project.Id, take);

        return (projectId, store.LoadTake(project.Id, take.Id)!);
    }

    private static void SeedTranscript(Clapper.Core.Storage.ProjectStore store, string projectId, string takeId, params (double Start, double End, string Text)[] words)
    {
        var transcript = new Transcript { Language = "en-US", HasWordTimings = true };
        foreach (var (start, end, text) in words)
        {
            transcript.Words.Add(new TranscriptWord { Start = start, End = end, Text = text });
        }

        store.SaveTranscript(projectId, takeId, transcript);
    }

    /// <summary>Reads the chapters embedded in a media file with ffprobe.</summary>
    private static List<(double At, string Title)> ProbeChapters(string videoPath)
    {
        var result = new ProcessRunner().Run("ffprobe",
        [
            "-v", "error",
            "-print_format", "json",
            "-show_chapters",
            videoPath,
        ], timeout: TimeSpan.FromMinutes(2));

        Assert.True(result.Success, $"ffprobe failed: {result.StdErr}");
        using var document = System.Text.Json.JsonDocument.Parse(result.StdOut);

        var chapters = new List<(double At, string Title)>();
        if (document.RootElement.TryGetProperty("chapters", out var array)
            && array.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            foreach (var chapter in array.EnumerateArray())
            {
                // ffprobe reports start_time as a decimal string ("0.000000").
                var start = double.Parse(chapter.GetProperty("start_time").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                var title = chapter.TryGetProperty("tags", out var tags)
                    && tags.TryGetProperty("title", out var titleElement)
                        ? titleElement.GetString() ?? string.Empty
                        : string.Empty;
                chapters.Add((start, title));
            }
        }

        return chapters;
    }

    // ---------------------------------------------------------------- review workflow

    [Fact]
    public void Review_workflow_lists_accepts_rejects_and_undoes_by_name()
    {
        var created = RunCli("new", "Review");
        var projectId = ProjectIdFrom(created.StdOut);

        var store = new Clapper.Core.Storage.ProjectStore(_root);
        var project = store.LoadProject(projectId)!;
        var take = store.CreateTake(project.Id, "Take 1");
        take.DurationSeconds = 20;
        store.SaveTake(project.Id, take);

        SeedTranscript(store, project.Id, take.Id,
            (0.0, 0.5, "So"),
            (0.5, 0.9, "um,"),
            (1.0, 1.5, "today"),
            (1.5, 2.0, "we"),
            (2.0, 2.5, "build"));

        var roughCut = RunCli("rough-cut", projectId);
        Assert.Equal(0, roughCut.ExitCode);
        Assert.Contains("proposal(s)", roughCut.StdOut);

        var listed = RunCli("proposals", projectId);
        Assert.Equal(0, listed.ExitCode);
        Assert.Contains("filler", listed.StdOut);
        Assert.Contains("waiting", listed.StdOut);

        var proposals = store.ListProposals(project.Id, EditStatus.Proposed);
        Assert.NotEmpty(proposals);
        var target = proposals[0];

        // Accept moves it into the plan.
        var accepted = RunCli("accept", projectId, target.Id);
        Assert.Equal(0, accepted.ExitCode);
        Assert.Contains("Accepted", accepted.StdOut);
        Assert.Contains(store.LoadPlan(project.Id), p => p.Id == target.Id);

        // Rejecting another keeps it out of the plan, forever.
        var stillProposed = store.ListProposals(project.Id, EditStatus.Proposed);
        var other = stillProposed.Count > 0 ? stillProposed[0] : null;
        if (other is not null)
        {
            var rejected = RunCli("reject", projectId, other.Id);
            Assert.Equal(0, rejected.ExitCode);
            Assert.DoesNotContain(store.LoadPlan(project.Id), p => p.Id == other.Id);
            Assert.Equal(EditStatus.Rejected, store.LoadProposal(project.Id, other.Id)!.Status);
        }

        // Undo puts the accepted edit back to proposed and out of the plan.
        var undone = RunCli("undo", projectId, target.Id);
        Assert.Equal(0, undone.ExitCode);
        Assert.DoesNotContain(store.LoadPlan(project.Id), p => p.Id == target.Id);
        Assert.Equal(EditStatus.Proposed, store.LoadProposal(project.Id, target.Id)!.Status);
    }

    [Fact]
    public void Events_command_shows_and_filters_the_log()
    {
        var created = RunCli("new", "Events");
        var projectId = ProjectIdFrom(created.StdOut);

        var store = new Clapper.Core.Storage.ProjectStore(_root);
        var project = store.LoadProject(projectId)!;
        var take = store.CreateTake(project.Id, "Take 1");

        var writer = store.OpenEventLog(project.Id, take.Id);
        writer.Append(new EventRecord { T = 3.0, Kind = EventKind.Command, Command = "./mvnw test", DurationMs = 8000, ExitCode = 0 });
        writer.Append(new EventRecord { T = 5.0, Kind = EventKind.Focus, App = "Code", File = "Program.cs", Line = 44 });

        var all = RunCli("events", projectId);
        Assert.Equal(0, all.ExitCode);
        Assert.Contains("./mvnw test", all.StdOut);
        Assert.Contains("Program.cs:44", all.StdOut);

        var onlyCommands = RunCli("events", projectId, "--kind", "command");
        Assert.Contains("./mvnw test", onlyCommands.StdOut);
        Assert.DoesNotContain("Program.cs", onlyCommands.StdOut);

        var windowed = RunCli("events", projectId, "--since", "4");
        Assert.DoesNotContain("./mvnw test", windowed.StdOut); // at 3.0s, before the window
        Assert.Contains("Program.cs", windowed.StdOut);
    }

    // ---------------------------------------------------------------- chapters and frames

    [SkippableFact]
    public void Chapters_command_shows_output_time_and_youtube_format()
    {
        Skip.If(!Ffmpeg, "ffmpeg is not on PATH.");

        var (projectId, take) = SeedProjectWithVideo(12);

        var store = new Clapper.Core.Storage.ProjectStore(_root);
        var writer = store.OpenEventLog(projectId, take.Id);
        writer.Append(new EventRecord { T = 0.0, Kind = EventKind.Marker, Label = "chapter", Text = "Intro" });
        writer.Append(new EventRecord { T = 6.0, Kind = EventKind.Marker, Label = "chapter", Text = "The middle" });

        SeedTranscript(store, projectId, take.Id, (0.0, 1.0, "hello"), (5.0, 6.0, "world"));
        Assert.Equal(0, RunCli("rough-cut", projectId).ExitCode);

        // Accept the chapter proposals.
        foreach (var chapter in store.ListProposals(projectId, EditStatus.Proposed).Where(p => p.Kind == EditKind.Chapter))
        {
            Assert.Equal(0, RunCli("accept", projectId, chapter.Id).ExitCode);
        }

        var chapters = RunCli("chapters", projectId);
        Assert.Equal(0, chapters.ExitCode);
        Assert.Contains("Intro", chapters.StdOut);
        Assert.Contains("The middle", chapters.StdOut);

        var youtube = RunCli("chapters", projectId, "--youtube");
        Assert.Equal(0, youtube.ExitCode);
        Assert.Contains("0:00 Intro", youtube.StdOut);
        Assert.Contains("0:06 The middle", youtube.StdOut);
    }

    [SkippableFact]
    public void Export_embeds_accepted_chapters_into_the_mp4()
    {
        Skip.If(!Ffmpeg, "ffmpeg is not on PATH.");

        var (projectId, take) = SeedProjectWithVideo(12);

        var store = new Clapper.Core.Storage.ProjectStore(_root);
        var writer = store.OpenEventLog(projectId, take.Id);
        writer.Append(new EventRecord { T = 0.0, Kind = EventKind.Marker, Label = "chapter", Text = "Intro" });
        writer.Append(new EventRecord { T = 8.0, Kind = EventKind.Marker, Label = "chapter", Text = "Wrap-up" });

        SeedTranscript(store, projectId, take.Id, (0.0, 1.0, "hello"), (5.0, 6.0, "world"));
        Assert.Equal(0, RunCli("rough-cut", projectId).ExitCode);
        foreach (var chapter in store.ListProposals(projectId, EditStatus.Proposed).Where(p => p.Kind == EditKind.Chapter))
        {
            Assert.Equal(0, RunCli("accept", projectId, chapter.Id).ExitCode);
        }

        var exported = RunCli("export", projectId, "--out", Path.Combine(_root, "with-chapters.mp4"));
        Assert.Equal(0, exported.ExitCode);

        var chapters = ProbeChapters(Path.Combine(_root, "with-chapters.mp4"));
        Assert.Equal(2, chapters.Count);
        Assert.Equal("Intro", chapters[0].Title);
        Assert.Equal(0.0, chapters[0].At, 1);
        Assert.Equal("Wrap-up", chapters[1].Title);
        Assert.Equal(8.0, chapters[1].At, 1);
    }

    [SkippableFact]
    public void Export_with_multiple_profiles_renders_every_remix()
    {
        Skip.If(!Ffmpeg, "ffmpeg is not on PATH.");

        var (projectId, _) = SeedProjectWithVideo(4, "Remix project");

        var exported = RunCli("export", projectId, "--profiles", "youtube,shorts");
        Assert.Equal(0, exported.ExitCode);

        var files = Directory.GetFiles(Path.Combine(_root, "projects"), "*.mp4", SearchOption.AllDirectories)
            .Where(f => f.Contains("exports"))
            .ToList();
        Assert.Equal(2, files.Count);

        var sizes = files.Select(ProbeMedia).ToList();
        Assert.Contains(sizes, s => s.Width == 1920 && s.Height == 1080); // youtube
        Assert.Contains(sizes, s => s.Width == 1080 && s.Height == 1920); // shorts
    }

    [SkippableFact]
    public void Export_joins_all_takes_or_the_chosen_ones_in_order()
    {
        Skip.If(!Ffmpeg, "ffmpeg is not on PATH.");

        var (projectId, first) = SeedProjectWithVideo(3, "Join project");
        var video = Path.Combine(new Clapper.Core.Storage.ProjectStore(_root).TakeDirectory(projectId, first.Id), "video.mp4");
        Assert.Equal(0, RunCli("add", projectId, "--video", video, "--title", "Second").ExitCode);
        var second = new Clapper.Core.Storage.ProjectStore(_root).ListTakes(projectId)[1];

        var output = Path.Combine(_root, "all.mp4");
        var all = RunCli("export", "--all-takes", projectId, "--profile", "x", "--out", output);
        Assert.Equal(0, all.ExitCode);
        Assert.Contains("Exporting all takes", all.StdOut);
        Assert.InRange(ProbeMedia(output).DurationSeconds, 5.9, 6.2);
        Assert.Equal(["Take 1", "Second"], ProbeChapters(output).Select(c => c.Title));

        Assert.Equal(0, RunCli("export", projectId, "--profile", "x", "--takes", $"{second.Id},{first.Id}", "--out", output).ExitCode);
        Assert.Equal(["Second", "Take 1"], ProbeChapters(output).Select(c => c.Title));

        Assert.Equal("0:00 Take 1\n0:03 Second\n", RunCli("chapters", projectId, "--all-takes", "--youtube").StdOut.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Joining_takes_explains_what_is_wrong_with_the_request()
    {
        var projectId = ProjectIdFrom(RunCli("new", "Join errors").StdOut);
        Assert.Contains("has no takes", RunCli("export", projectId, "--all-takes").StdErr);

        var take = new Clapper.Core.Storage.ProjectStore(_root).CreateTake(projectId, "Take");
        Assert.Contains("only one of --take and --all-takes", RunCli("export", projectId, "--all-takes", "--take", take.Id).StdErr);
        Assert.Contains("only one of --take and --takes", RunCli("export", projectId, "--takes", take.Id, "--take", take.Id).StdErr);
        Assert.Contains("Take 'nope' not found", RunCli("export", projectId, "--takes", $"{take.Id},nope").StdErr);
        Assert.Contains("--takes needs take ids", RunCli("export", projectId, "--takes").StdErr);
        Assert.Contains("listed twice", RunCli("export", projectId, "--takes", $"{take.Id},{take.Id}").StdErr);
    }

    [SkippableFact]
    public void Frame_command_extracts_a_real_png()
    {
        Skip.If(!Ffmpeg, "ffmpeg is not on PATH.");

        var (projectId, take) = SeedProjectWithVideo(6, "Frame project");

        var framePath = Path.Combine(_root, "frame.png");
        var result = RunCli("frame", projectId, "--time", "2.5", "--out", framePath);
        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(framePath));
        Assert.True(new FileInfo(framePath).Length > 1_000, "the PNG should have real content");
        Assert.NotNull(take); // seeded take exists
    }

    // ---------------------------------------------------------------- import and transcript-less editing

    [SkippableFact]
    public void Add_imports_an_existing_video_as_a_take()
    {
        Skip.If(!Ffmpeg, "ffmpeg is not on PATH (add probes the imported file).");

        var created = RunCli("new", "Import");
        var projectId = ProjectIdFrom(created.StdOut);

        // A real video file "from somewhere else" — the kind a user would import.
        var sourceVideo = Path.Combine(_root, "someone-elses-recording.mp4");
        var synth = new ProcessRunner().Run("ffmpeg",
        [
            "-y", "-v", "error",
            "-f", "lavfi", "-i", "testsrc2=size=800x600:rate=25:duration=5",
            "-f", "lavfi", "-i", "sine=frequency=300:sample_rate=44100:duration=5",
            "-c:v", "libx264", "-preset", "ultrafast", "-crf", "28", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-shortest",
            sourceVideo,
        ], timeout: TimeSpan.FromMinutes(5));
        Assert.True(synth.Success, synth.StdErr);

        var added = RunCli("add", projectId, "--video", sourceVideo, "--title=Imported take");
        Assert.Equal(0, added.ExitCode);
        Assert.Contains("Added take", added.StdOut);
        Assert.Contains("800x600", added.StdOut);

        var store = new Clapper.Core.Storage.ProjectStore(_root);
        var project = store.LoadProject(projectId)!;
        var take = Assert.Single(store.ListTakes(project.Id));
        Assert.Equal("Imported take", take.Title);
        Assert.Equal("video.mp4", take.VideoFile);
        Assert.InRange(take.DurationSeconds, 4.5, 5.5);
        Assert.Equal(800, take.SourceWidth);
        Assert.Equal(600, take.SourceHeight);
        Assert.True(File.Exists(Path.Combine(store.TakeDirectory(project.Id, take.Id), "video.mp4")));

        // The original file is untouched: add copies, it never moves.
        Assert.True(File.Exists(sourceVideo));
    }

    [Fact]
    public void Rough_cut_works_without_a_transcript_using_only_the_event_log()
    {
        var created = RunCli("new", "No transcript");
        var projectId = ProjectIdFrom(created.StdOut);

        var store = new Clapper.Core.Storage.ProjectStore(_root);
        var project = store.LoadProject(projectId)!;
        var take = store.CreateTake(project.Id, "Silent screen take");
        take.DurationSeconds = 60;
        store.SaveTake(project.Id, take);

        var writer = store.OpenEventLog(project.Id, take.Id);
        writer.Append(new EventRecord { T = 1.0, Kind = EventKind.Marker, Label = "chapter", Text = "Intro" });
        writer.Append(new EventRecord { T = 20.0, Kind = EventKind.Command, Command = "./mvnw test", DurationMs = 30000, ExitCode = 0 });
        writer.Append(new EventRecord { T = 55.0, Kind = EventKind.Marker, Label = "chapter", Text = "Wrap-up" });

        var roughCut = RunCli("rough-cut", projectId);
        Assert.Equal(0, roughCut.ExitCode);
        Assert.Contains("proposal(s)", roughCut.StdOut);
        Assert.Contains("no transcript", roughCut.StdOut); // the hint explains what was possible

        var proposals = store.ListProposals(projectId);
        Assert.Equal(2, proposals.Count(p => p.Kind == EditKind.Chapter));
        Assert.Single(proposals, p => p.Kind == EditKind.SpeedUp); // the 30s build is sped up, not cut
    }

    // ---------------------------------------------------------------- recording

    [SkippableFact]
    public void Record_captures_a_real_take_with_audio_and_finalizes_it()
    {
        Skip.If(!Ffmpeg, "ffmpeg is not on PATH.");

        var created = RunCli("new", "Recording project");
        var projectId = ProjectIdFrom(created.StdOut);

        // --test-pattern --mic records a synthetic pattern plus a tone: no screen, no room noise,
        // but the full recorder lifecycle runs: chunks → graceful stop → concat → probe → meta.
        var recorded = RunCli("record", projectId, "--test-pattern", "--mic", "--duration", "3", "--title=CI take");
        Assert.Equal(0, recorded.ExitCode);
        Assert.Contains("Recorded", recorded.StdOut);

        var store = new Clapper.Core.Storage.ProjectStore(_root);
        var project = store.LoadProject(projectId)!;
        var take = Assert.Single(store.ListTakes(project.Id));

        Assert.Equal("CI take", take.Title);
        Assert.Equal("video.mp4", take.VideoFile);
        Assert.Equal(TakeStatus.Recorded, take.Status);
        Assert.InRange(take.DurationSeconds, 2.5, 4.0);

        var videoPath = Path.Combine(store.TakeDirectory(project.Id, take.Id), "video.mp4");
        Assert.True(File.Exists(videoPath));

        var probe = ProbeMedia(videoPath);
        Assert.True(probe.HasVideo);
        Assert.True(probe.HasAudio); // the tone stands in for the microphone
        Assert.InRange(probe.DurationSeconds, 2.5, 4.0);

        // The chunks are gone from the way: only the finalized video remains as the take's file.
        var chunks = Directory.GetFiles(store.TakeDirectory(project.Id, take.Id), "chunk_*.mp4");
        Assert.Empty(chunks);
    }

    [SkippableFact]
    public void Record_crash_safety_earlier_chunks_survive_a_killed_process()
    {
        Skip.If(!Ffmpeg, "ffmpeg is not on PATH.");

        // Record with 1-second chunks; kill ffmpeg mid-recording; the chunks before the kill are
        // complete files and concat still finalizes them. This is the crash-safety promise.
        var created = RunCli("new", "Crash project");
        var projectId = ProjectIdFrom(created.StdOut);

        var store = new Clapper.Core.Storage.ProjectStore(_root);
        var project = store.LoadProject(projectId)!;
        var take = store.CreateTake(project.Id, "Crash take");
        var takeDirectory = store.TakeDirectory(project.Id, take.Id);
        Directory.CreateDirectory(takeDirectory);

        using var recorder = new Clapper.Core.Recording.ScreenRecorder(new ProcessRunner());
        recorder.Start(
            new Clapper.Core.Recording.RecordingSpec
            {
                TestPattern = true, // paced to real time by -re inside the builder
                RecordMic = true,
                SegmentSeconds = 2,
                MaxDurationSeconds = 30,
            },
            takeDirectory);

        // Wait until three chunks are on disk: chunks 000 and 001 are then closed and complete,
        // and chunk 002 is being written. Killing at this point is a genuine mid-recording crash.
        var deadline = DateTime.UtcNow.AddSeconds(30);
        IReadOnlyList<string> chunks;
        while ((chunks = Clapper.Core.Recording.ScreenRecorder.ListChunks(takeDirectory)).Count < 3
            && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(200);
        }

        Assert.True(chunks.Count >= 3, $"the recording did not produce chunks in time (found {chunks.Count})");

        // Simulate the crash: hard-kill the process tree without a graceful stop.
        recorder.KillRecording();
        var recorded = Clapper.Core.Recording.ScreenRecorder.ListChunks(takeDirectory).Count * 2; // a busy computer may have begun a fourth

        var recovered = RunCli("recover", projectId);
        Assert.Equal(0, recovered.ExitCode);
        Assert.Contains("Crash take", recovered.StdOut);
        Assert.Contains("Nothing to recover", RunCli("recover", projectId).StdOut);
        Assert.Equal("video.mp4", store.LoadTake(project.Id, take.Id)!.VideoFile);

        var probe = ProbeMedia(Path.Combine(takeDirectory, "video.mp4"));
        Assert.True(probe.HasVideo);
        // Every chunk but the last is complete (4s at least); the last may or may not have closed by the kill.
        Assert.InRange(probe.DurationSeconds, recorded - 2.5, recorded + 0.5);
    }

    [Fact]
    public void Accept_all_and_several_ids_at_once()
    {
        var store = new Clapper.Core.Storage.ProjectStore(_root);
        var project = store.CreateProject("Bulk");
        var take = store.CreateTake(project.Id, "Take");
        for (var i = 1; i <= 4; i++)
        {
            store.SaveProposal(project.Id, new Clapper.Core.Domain.EditProposal { Id = $"e{i}", TakeId = take.Id, Start = i, End = i + 0.5 });
        }

        Assert.Equal(1, RunCli("accept", project.Id, "e1", "typo").ExitCode);
        Assert.Empty(store.LoadPlan(project.Id)); // all or nothing

        Assert.Equal(0, RunCli("reject", project.Id, "e1", "e2").ExitCode);
        Assert.Equal(0, RunCli("accept", "--all", project.Id).ExitCode);
        Assert.Equal(["e3", "e4"], store.LoadPlan(project.Id).Select(p => p.Id));
        Assert.Equal(Clapper.Core.Domain.TakeStatus.Edited, store.LoadTake(project.Id, take.Id)!.Status);
    }

    [Fact]
    public void Delete_needs_a_yes()
    {
        var projectId = ProjectIdFrom(RunCli("new", "Precious").StdOut);

        Assert.Equal(1, RunCli("delete", projectId).ExitCode);
        Assert.Contains(projectId, RunCli("list").StdOut);
        Assert.Equal(0, RunCli("delete", projectId, "--yes").ExitCode);
        Assert.DoesNotContain(projectId, RunCli("list").StdOut);
    }

    [Fact]
    public void Wrong_option_values_are_explained()
    {
        var projectId = ProjectIdFrom(RunCli("new", "Options").StdOut);

        Assert.Contains("--duration needs a number", RunCli("record", projectId, "--test-pattern", "--duration", "soon").StdErr);
        Assert.Contains("Usage: clapper", RunCli("record", projectId, "--help").StdOut);
    }

    [Fact]
    public void A_recording_that_cannot_start_leaves_no_empty_take()
    {
        var projectId = ProjectIdFrom(RunCli("new", "No ffmpeg").StdOut);

        var result = RunCli("record", projectId, "--test-pattern", "--ffmpeg", "no-such-ffmpeg");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("no-such-ffmpeg", result.StdErr);
        Assert.Empty(new Clapper.Core.Storage.ProjectStore(_root).ListTakes(projectId));
    }

    [Fact]
    public void System_sound_takes_no_value_and_leaves_no_take_when_it_cannot_start()
    {
        var projectId = ProjectIdFrom(RunCli("new", "No sound").StdOut);

        var result = RunCli("record", "--system-sound", projectId, "--test-pattern", "--ffmpeg", "no-such-ffmpeg");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("test pattern + system sound", result.StdOut);
        Assert.Contains("error:", result.StdErr); // no ffmpeg, no playback device or not supported, depending on the machine
        Assert.Empty(new Clapper.Core.Storage.ProjectStore(_root).ListTakes(projectId));
    }
}
