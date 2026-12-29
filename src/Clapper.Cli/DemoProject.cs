using Clapper.Core.Domain;
using Clapper.Core.Editing;
using Clapper.Core.Export;
using Clapper.Core.Runtime;
using Clapper.Core.Storage;

namespace Clapper.Cli;

/// <summary>
/// Builds a complete demo project out of thin air: a synthetic 40-second video, a hand-crafted
/// transcript with fillers, a pause, a restart and a build wait, plus an event log with a
/// (masked) secret. Then it rough-cuts, accepts and exports — the whole loop, no camera needed.
/// This is what `clapper demo` runs, and what the integration tests verify end to end.
/// </summary>
public static class DemoProject
{
    public const double TakeDuration = 40.0;

    public sealed record Result(string ProjectId, string TakeId, int ProposalCount, double SavedSeconds, string ExportPath);

    public static Result Create(ProjectStore store, FfmpegExporter exporter, IProcessRunner runner, TextWriter stdout)
    {
        stdout.WriteLine("Creating a demo project — synthesizing video, transcript and event log...");

        var project = store.CreateProject("Demo: rough cut in action");
        var take = store.CreateTake(project.Id, "Demo take");
        take.DurationSeconds = TakeDuration;
        take.VideoFile = "video.mp4";
        take.HasAudio = true;

        var takeDirectory = store.TakeDirectory(project.Id, take.Id);
        Directory.CreateDirectory(takeDirectory);
        var videoPath = Path.Combine(takeDirectory, "video.mp4");

        SynthesizeVideo(runner, exporter.FfmpegPath, videoPath);

        var source = exporter.Probe(videoPath);
        take.SourceWidth = source.Width;
        take.SourceHeight = source.Height;
        take.HasAudio = source.HasAudio;
        take.DurationSeconds = source.DurationSeconds ?? TakeDuration;
        store.SaveTake(project.Id, take);

        WriteTranscript(store, project, take);
        WriteEvents(store, project, take);

        // Rough cut: the engine reads transcript + event log and proposes edits.
        var transcript = store.LoadTranscript(project.Id, take.Id)!;
        var events = store.LoadEvents(project.Id, take.Id);
        var proposals = RoughCutEngine.Propose(take.Id, transcript, events, take.DurationSeconds);
        store.ReplaceProposals(project.Id, take.Id, proposals);

        stdout.WriteLine($"Rough cut proposed {proposals.Count} edits:");
        foreach (var proposal in proposals)
        {
            stdout.WriteLine($"  {proposal.Id}  {proposal.Kind,-8} {proposal.Start,6:0.0}s–{proposal.End,6:0.0}s  {proposal.Reason}");
        }

        // The demo accepts everything so the export shows the result; real users review each one.
        foreach (var proposal in proposals)
        {
            store.SetProposalStatus(project.Id, proposal.Id, EditStatus.Accepted);
        }

        var saved = proposals.Where(p => p.Kind == EditKind.Cut).Sum(p => p.End - p.Start)
            + proposals.Where(p => p.Kind == EditKind.SpeedUp && p.Speed is > 1)
                .Sum(p => (p.End - p.Start) * (1 - 1 / p.Speed!.Value));

        // Compile the accepted plan and render it.
        var plan = TimelineCompiler.Compile(take.Id, take.DurationSeconds, store.LoadPlan(project.Id));
        var exportPath = Path.Combine(store.ExportsDirectory(project.Id), "demo-rough-cut.mp4");
        var result = exporter.Export(videoPath, plan, ExportProfile.YouTube, exportPath, source);
        if (!result.Success)
        {
            throw new InvalidOperationException($"Export failed (exit {result.ExitCode}): {result.StdErr}");
        }

        take.Status = TakeStatus.Exported;
        store.SaveTake(project.Id, take);

        var outputDuration = plan.Sum(s => s.OutputDuration);
        stdout.WriteLine($"Accepted {proposals.Count} edits — the {take.DurationSeconds:0}s take became {outputDuration:0.0}s ({saved:0.0}s saved).");

        return new Result(project.Id, take.Id, proposals.Count, Math.Round(saved, 1), exportPath);
    }

    private static void SynthesizeVideo(IProcessRunner runner, string ffmpeg, string videoPath)
    {
        // A moving test pattern with a tone: enough signal to prove cuts, speed and audio work.
        var result = runner.Run(ffmpeg,
        [
            "-y",
            "-f", "lavfi", "-i", $"testsrc2=size=1280x720:rate=30:duration={TakeDuration:0}",
            "-f", "lavfi", "-i", $"sine=frequency=440:sample_rate=44100:duration={TakeDuration:0}",
            "-c:v", "libx264", "-preset", "ultrafast", "-crf", "23", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-shortest",
            videoPath,
        ], timeout: TimeSpan.FromMinutes(10));

        if (!result.Success)
        {
            throw new InvalidOperationException($"Could not synthesize the demo video: {result.StdErr}");
        }
    }

    private static void WriteTranscript(ProjectStore store, Project project, TakeMeta take)
    {
        var transcript = new Transcript { Language = "en-US", HasWordTimings = true };

        // Sentence 1 is a failed attempt: "So today we build" — no terminal punctuation,
        // and sentence 2 starts the same way. The rough cut detects the restart.
        AddWords(transcript,
            (0.0, 0.6, "So"),
            (0.6, 1.2, "today"),
            (1.2, 1.8, "we"),
            (1.8, 2.4, "build"));
        transcript.Segments.Add(new TranscriptSegment { Start = 0.0, End = 3.0, Text = "So today we build" });

        // Sentence 2 is the real one, with a filler "um" in the middle.
        AddWords(transcript,
            (3.5, 4.1, "So"),
            (4.1, 4.7, "today"),
            (4.7, 5.3, "we"),
            (5.3, 5.9, "build"),
            (5.9, 6.3, "um"),
            (6.6, 7.0, "a"),
            (7.0, 7.6, "REST"),
            (7.6, 8.2, "API"));
        transcript.Segments.Add(new TranscriptSegment { Start = 3.5, End = 8.2, Text = "So today we build um a REST API" });

        // A 13.8-second silence while ./mvnw test runs (see the event log): the rough cut
        // speeds the build up instead of cutting it, because viewers should see it finish.
        AddWords(transcript,
            (22.0, 22.6, "and"),
            (22.6, 23.0, "it"),
            (23.0, 23.6, "passed"));
        transcript.Segments.Add(new TranscriptSegment { Start = 22.0, End = 23.6, Text = "and it passed" });

        store.SaveTranscript(project.Id, take.Id, transcript);
    }

    private static void WriteEvents(ProjectStore store, Project project, TakeMeta take)
    {
        var writer = store.OpenEventLog(project.Id, take.Id);
        writer.Append(new EventRecord { T = 0.2, Kind = EventKind.Focus, App = "Code", WindowTitle = "Program.cs — demo — Visual Studio Code" });
        writer.Append(new EventRecord { T = 1.0, Kind = EventKind.Typing, CharCount = 12 });

        // A secret in a command line: the masker redacts it before it ever touches disk.
        // (Assembled from fragments so GitHub push protection does not flag the source.)
        writer.Append(new EventRecord { T = 4.0, Kind = EventKind.Command, Command = "export DEMO_TOKEN=sk-" + "demo-abcdefghijklmnop1234567890", DurationMs = 120, ExitCode = 0 });

        // The build the viewer waits through.
        writer.Append(new EventRecord { T = 12.0, Kind = EventKind.Command, Command = "./mvnw test", DurationMs = 8000, ExitCode = 0 });

        writer.Append(new EventRecord { T = 21.0, Kind = EventKind.Focus, App = "WindowsTerminal", WindowTitle = "pwsh" });
        writer.Append(new EventRecord { T = 23.8, Kind = EventKind.Typing, CharCount = 5 });
    }

    private static void AddWords(Transcript transcript, params (double Start, double End, string Text)[] words)
    {
        foreach (var (start, end, text) in words)
        {
            transcript.Words.Add(new TranscriptWord { Start = start, End = end, Text = text });
        }
    }
}
