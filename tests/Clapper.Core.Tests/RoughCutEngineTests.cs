using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;
using Xunit;

namespace PatBaumgartner.Clapper.Core.Tests;

public class RoughCutEngineTests
{
    private static Transcript WordTimedTranscript(params (double Start, double End, string Text)[] words)
    {
        var transcript = new Transcript { HasWordTimings = true };
        foreach (var (start, end, text) in words)
        {
            transcript.Words.Add(new TranscriptWord { Start = start, End = end, Text = text });
        }

        return transcript;
    }

    private static EventRecord Command(double t, string command, long durationMs, int exitCode = 0) => new()
    {
        T = t,
        Kind = EventKind.Command,
        Command = command,
        DurationMs = durationMs,
        ExitCode = exitCode,
    };

    [Fact]
    public void Proposes_cut_for_filler_word()
    {
        var transcript = WordTimedTranscript(
            (0.0, 0.5, "So"),
            (0.5, 0.9, "um,"),
            (1.0, 1.5, "hello"));

        var proposals = RoughCutEngine.Propose("take-1", transcript, [], 10.0);

        var filler = Assert.Single(proposals, p => p.Reason.Contains("filler"));
        Assert.Equal(EditKind.Cut, filler.Kind);
        Assert.InRange(filler.Start, 0.45, 0.55);
        Assert.InRange(filler.End, 0.9, 0.95);
    }

    [Fact]
    public void Filler_cut_does_not_swallow_neighbouring_words()
    {
        // Filler touching the next word: the cut must stop at the next word's start.
        var transcript = WordTimedTranscript(
            (0.0, 0.5, "So"),
            (0.5, 1.0, "um"),
            (1.0, 1.5, "hello"));

        var proposals = RoughCutEngine.Propose("take-1", transcript, [], 10.0);

        var filler = Assert.Single(proposals, p => p.Reason.Contains("filler"));
        Assert.True(filler.End <= 1.0 + 0.001, $"cut ends at {filler.End}, must not pass the next word at 1.0");
    }

    [Fact]
    public void Keeps_filler_when_removal_is_off()
    {
        var transcript = WordTimedTranscript((0.0, 0.5, "um"));
        var proposals = RoughCutEngine.Propose("take-1", transcript, [], 10.0, new RoughCutOptions { RemoveFillers = false });
        Assert.DoesNotContain(proposals, p => p.Reason.Contains("filler"));
    }

    [Fact]
    public void Cuts_pause_but_keeps_air_on_both_sides()
    {
        var transcript = WordTimedTranscript(
            (0.0, 1.0, "hello"),
            (4.0, 5.0, "world"));

        // takeDuration 5.2 keeps the trailing silence too short for a dead-air cut,
        // so the pause cut is the only proposal.
        var proposals = RoughCutEngine.Propose("take-1", transcript, [], 5.2);

        var pause = Assert.Single(proposals);
        Assert.Equal(EditKind.Cut, pause.Kind);
        Assert.Equal(1.15, pause.Start, 3); // 1.0 + 0.15 keep-air
        Assert.Equal(3.85, pause.End, 3);   // 4.0 - 0.15 keep-air
        Assert.Contains("pause", pause.Reason);
    }

    [Fact]
    public void Short_pause_is_left_alone()
    {
        var transcript = WordTimedTranscript(
            (0.0, 1.0, "hello"),
            (1.8, 2.5, "world")); // 0.8s gap < 1.2s threshold

        var proposals = RoughCutEngine.Propose("take-1", transcript, [], 3.0);
        Assert.Empty(proposals);
    }

    [Fact]
    public void Long_silence_without_events_is_dead_air()
    {
        var transcript = WordTimedTranscript(
            (0.0, 1.0, "hello"),
            (10.0, 11.0, "world")); // 9s gap > 4s dead-air threshold

        var proposals = RoughCutEngine.Propose("take-1", transcript, [], 12.0);

        var deadAir = Assert.Single(proposals);
        Assert.Contains("dead air", deadAir.Reason);
    }

    [Fact]
    public void Build_run_is_sped_up_instead_of_cut()
    {
        var transcript = WordTimedTranscript(
            (0.0, 1.0, "now the tests"),
            (25.0, 26.0, "and they passed"));

        // ./mvnw test started at 1.5s and ran for 20s, covering the silence.
        var events = new[] { Command(1.5, "./mvnw test", 20_000) };

        var proposals = RoughCutEngine.Propose("take-1", transcript, events, 30.0);

        var speedUp = Assert.Single(proposals, p => p.Kind == EditKind.SpeedUp);
        Assert.Equal(4.0, speedUp.Speed);
        Assert.Equal(1.5, speedUp.Start, 3);
        Assert.Equal(21.5, speedUp.End, 3);
        Assert.Contains("sped up", speedUp.Reason);
        Assert.DoesNotContain(proposals, p => p.Kind == EditKind.Cut && p.Reason.Contains("pause"));
    }

    [Fact]
    public void Short_command_is_not_sped_up()
    {
        var transcript = WordTimedTranscript(
            (0.0, 1.0, "hello"),
            (6.0, 7.0, "world")); // 5s gap

        var events = new[] { Command(1.2, "git status", 1500) }; // only 1.5s

        var proposals = RoughCutEngine.Propose("take-1", transcript, events, 10.0);

        Assert.DoesNotContain(proposals, p => p.Kind == EditKind.SpeedUp);
    }

    [Fact]
    public void Trims_leading_and_trailing_dead_air()
    {
        var transcript = WordTimedTranscript((6.0, 7.0, "hello"));

        var proposals = RoughCutEngine.Propose("take-1", transcript, [], 20.0);

        Assert.Contains(proposals, p => p.Reason.Contains("start") && p.Start == 0 && p.End == 5.85);
        Assert.Contains(proposals, p => p.Reason.Contains("end") && p.End == 20.0);
    }

    [Fact]
    public void Cuts_the_second_of_doubled_words()
    {
        var transcript = WordTimedTranscript(
            (0.0, 0.4, "the"),
            (0.4, 0.8, "the"),
            (0.9, 1.3, "quick"));

        var proposals = RoughCutEngine.Propose("take-1", transcript, [], 10.0);

        var doubled = Assert.Single(proposals, p => p.Reason.Contains("doubled"));
        Assert.InRange(doubled.Start, 0.35, 0.45);
        Assert.True(doubled.End <= 0.9 + 0.001);
    }

    [Fact]
    public void Detects_restart_when_next_sentence_repeats_the_previous_tail()
    {
        var transcript = WordTimedTranscript(
            (0.0, 1.0, "So"),
            (1.0, 1.6, "today"),
            (1.6, 2.2, "we"),
            (2.2, 3.0, "build"),
            (3.0, 4.0, "So"),
            (4.0, 4.6, "today"),
            (4.6, 5.2, "we"),
            (5.2, 6.0, "build"),
            (6.0, 6.6, "a"),
            (6.6, 7.2, "REST"),
            (7.2, 7.8, "API"));
        transcript.Segments.Add(new TranscriptSegment { Start = 0.0, End = 3.0, Text = "So today we build" });
        transcript.Segments.Add(new TranscriptSegment { Start = 3.0, End = 7.8, Text = "So today we build a REST API" });

        var proposals = RoughCutEngine.Propose("take-1", transcript, [], 10.0);

        // Pattern 1 (do-over): the failed attempt "So today we build" has no terminal punctuation
        // and the retry is longer, so the whole failed attempt is proposed for removal.
        var restart = Assert.Single(proposals, p => p.Reason.Contains("restart"));
        Assert.Equal(EditKind.Cut, restart.Kind);
        Assert.Equal(0.0, restart.Start, 3);
        Assert.Equal(3.0, restart.End, 3);
    }

    [Fact]
    public void Does_not_flag_a_complete_sentence_that_similarly_starts_its_successor()
    {
        var transcript = WordTimedTranscript(
            (0.0, 1.0, "Now"),
            (1.0, 1.6, "let's"),
            (1.6, 2.2, "look"),
            (2.2, 3.0, "code."),
            (3.0, 4.0, "Now"),
            (4.0, 4.6, "let's"),
            (4.6, 5.2, "look"),
            (5.2, 6.0, "at"),
            (6.0, 6.6, "the"),
            (6.6, 7.2, "tests"));
        transcript.Segments.Add(new TranscriptSegment { Start = 0.0, End = 3.0, Text = "Now let's look code." });
        transcript.Segments.Add(new TranscriptSegment { Start = 3.0, End = 7.2, Text = "Now let's look at the tests" });

        var proposals = RoughCutEngine.Propose("take-1", transcript, [], 10.0);

        // The first sentence ended with a period: it was a complete thought, not a failed attempt.
        Assert.DoesNotContain(proposals, p => p.Reason.Contains("restart"));
    }

    [Fact]
    public void Flagged_retake_markers_produce_a_cut()
    {
        // Three short sentences with no gap over the pause threshold; the flag spans the middle one.
        var transcript = WordTimedTranscript(
            (0.0, 1.0, "hello"),
            (2.0, 3.0, "world"),
            (4.0, 5.0, "again"));
        var events = new[]
        {
            new EventRecord { T = 1.2, Kind = EventKind.Marker, Label = "retake", Text = "start" },
            new EventRecord { T = 3.8, Kind = EventKind.Marker, Label = "retake", Text = "end" },
        };

        var proposals = RoughCutEngine.Propose("take-1", transcript, events, 6.0);

        var retake = Assert.Single(proposals, p => p.Reason == "flagged retake");
        Assert.Equal(1.2, retake.Start, 3);
        Assert.Equal(3.8, retake.End, 3);
    }

    [Fact]
    public void Overlapping_proposals_are_resolved_without_overlap()
    {
        // A long pause (cut) that also contains a filler word: results must not overlap.
        var transcript = WordTimedTranscript(
            (0.0, 1.0, "hello"),
            (2.0, 2.4, "um"),
            (8.0, 9.0, "world"));

        var proposals = RoughCutEngine.Propose("take-1", transcript, [], 10.0);

        Assert.NotEmpty(proposals);
        var ordered = proposals.OrderBy(p => p.Start).ToList();
        for (var i = 1; i < ordered.Count; i++)
        {
            Assert.True(ordered[i].Start >= ordered[i - 1].End - 0.001,
                $"proposals overlap: {ordered[i - 1]} and {ordered[i]}");
        }
    }

    [Fact]
    public void Everything_is_clamped_to_the_take()
    {
        var transcript = WordTimedTranscript((0.0, 0.5, "um"), (5.0, 5.5, "end"));

        var proposals = RoughCutEngine.Propose("take-1", transcript, [], 5.5);

        Assert.All(proposals, p =>
        {
            Assert.InRange(p.Start, 0, 5.5);
            Assert.InRange(p.End, 0, 5.5);
            Assert.True(p.End > p.Start);
        });
    }

    [Fact]
    public void Proposal_ids_are_stable_and_sequential()
    {
        var transcript = WordTimedTranscript(
            (0.0, 0.5, "um"),
            (1.0, 1.5, "hello"),
            (6.0, 6.5, "um"));

        var first = RoughCutEngine.Propose("take-1", transcript, [], 10.0);
        var second = RoughCutEngine.Propose("take-1", transcript, [], 10.0);

        Assert.Equal(first.Select(p => p.Id), second.Select(p => p.Id));
        Assert.All(first, (p, i) => Assert.Equal($"rc-{i + 1:000}", p.Id));
    }

    [Fact]
    public void Transcripts_without_word_timings_skip_time_based_rules()
    {
        var transcript = new Transcript { HasWordTimings = false };
        transcript.Segments.Add(new TranscriptSegment { Start = 0, End = 5, Text = "So today we build" });
        transcript.Segments.Add(new TranscriptSegment { Start = 5, End = 9, Text = "So today we build a REST API" });

        var proposals = RoughCutEngine.Propose("take-1", transcript, [], 10.0);

        Assert.DoesNotContain(proposals, p => p.Reason.Contains("restart"));
    }

    // ---------------------------------------------------------------- chapters from markers

    [Fact]
    public void Chapter_markers_become_chapter_proposals()
    {
        var transcript = WordTimedTranscript((0.0, 1.0, "hello"));
        var events = new List<EventRecord>
        {
            new() { T = 0.0, Kind = EventKind.Marker, Label = "chapter", Text = "Intro" },
            new() { T = 8.0, Kind = EventKind.Marker, Label = "chapter", Text = " The build " },
        };

        var proposals = RoughCutEngine.Propose("take-1", transcript, events, 10.0);

        var chapters = proposals.Where(p => p.Kind == EditKind.Chapter).ToList();
        Assert.Equal(2, chapters.Count);
        Assert.Equal("Intro", chapters[0].Text);
        Assert.Equal(0.0, chapters[0].Start);
        Assert.Equal("The build", chapters[1].Text); // trimmed
        Assert.Equal(8.0, chapters[1].Start);
        Assert.All(chapters, p => Assert.Equal("take-1", p.TakeId));
        Assert.All(chapters, p => Assert.Equal(EditStatus.Proposed, p.Status));
    }

    [Fact]
    public void Chapter_ids_continue_the_rough_cut_sequence()
    {
        var transcript = WordTimedTranscript(
            (0.0, 0.5, "um"),
            (1.0, 1.5, "hello"));
        var events = new List<EventRecord>
        {
            new() { T = 5.0, Kind = EventKind.Marker, Label = "chapter", Text = "Mid" },
        };

        var proposals = RoughCutEngine.Propose("take-1", transcript, events, 10.0);

        Assert.NotEmpty(proposals);
        var ids = proposals.Select(p => p.Id).ToList();
        Assert.Distinct(ids);
        Assert.Equal(proposals.Count, ids.Count);
    }

    [Fact]
    public void Without_a_transcript_long_commands_are_still_sped_up()
    {
        // A silent screen take with a shell hook: no speech to protect, so the event log alone
        // drives the build speed-up.
        var events = new List<EventRecord>
        {
            Command(10.0, "./mvnw test", 30000),
            Command(50.0, "echo hi", 200), // too short to ever speed up
        };

        var proposals = RoughCutEngine.Propose("take-1", new Transcript(), events, 60.0);

        var speedUp = Assert.Single(proposals, p => p.Kind == EditKind.SpeedUp);
        Assert.Equal(10.0, speedUp.Start);
        Assert.Equal(40.0, speedUp.End);
        Assert.Equal(4.0, speedUp.Speed);
    }

    [Fact]
    public void Other_marker_labels_do_not_become_chapters()
    {
        var transcript = WordTimedTranscript((0.0, 1.0, "hello"));
        var events = new List<EventRecord>
        {
            new() { T = 2.0, Kind = EventKind.Marker, Label = "retake", Text = "start" },
            new() { T = 3.0, Kind = EventKind.Marker, Label = "note", Text = "not a chapter" },
            new() { T = 4.0, Kind = EventKind.Marker, Text = "no label either" },
        };

        var proposals = RoughCutEngine.Propose("take-1", transcript, events, 10.0);

        Assert.DoesNotContain(proposals, p => p.Kind == EditKind.Chapter);
    }

    private static EventRecord Click(double t, double x, double y) => new() { T = t, Kind = EventKind.Click, Count = 1, X = x, Y = y };

    [Fact]
    public void Clicks_in_the_same_place_become_one_zoom_that_stays_inside_the_frame()
    {
        var zooms = RoughCutEngine.Propose("take-1", new Transcript(), [Click(10, 0.95, 0.1), Click(11, 0.9, 0.05)], 60)
            .Where(p => p.Kind == EditKind.Zoom).ToList();

        var zoom = Assert.Single(zooms);
        Assert.Equal((9.4, 13.0), (zoom.Start, zoom.End));
        Assert.Equal(new EditRegion(0.5, 0, 0.5, 0.5), zoom.Region);
        Assert.Equal("take-1", zoom.TakeId);
    }

    [Fact]
    public void Clicks_without_a_position_or_during_a_build_do_not_zoom()
    {
        var events = new EventRecord[]
        {
            new() { T = 5, Kind = EventKind.Click, Count = 3 },
            new() { T = 10, Kind = EventKind.Command, Command = "make", DurationMs = 10_000 },
            Click(12, 0.5, 0.5),
        };

        Assert.DoesNotContain(RoughCutEngine.Propose("take-1", new Transcript(), events, 60), p => p.Kind == EditKind.Zoom);
    }

    /// <summary>One word every 0.4 seconds.</summary>
    private static IEnumerable<TranscriptWord> Spoken(double start, string sentence) => sentence.Split(' ')
        .Select((word, index) => new TranscriptWord { Text = word, Start = start + index * 0.4, End = start + index * 0.4 + 0.4 });

    [Fact]
    public void A_restart_is_found_inside_one_whisper_segment_and_despite_the_period()
    {
        TranscriptWord[] words =
        [
            .. Spoken(0, "So today we write."),
            .. Spoken(2, "So today we write a service."),
        ];
        var transcript = new Transcript
        {
            Words = [.. words],
            Segments = [new TranscriptSegment { Start = 0, End = 4.4, Text = string.Join(' ', words.Select(w => w.Text)) }],
        };

        var cut = Assert.Single(RoughCutEngine.Propose("take-1", transcript, [], 4.4));

        Assert.StartsWith("restart", cut.Reason);
        Assert.Equal((0, 1.6), (cut.Start, cut.End));
    }

    [Fact]
    public void Two_finished_sentences_that_begin_alike_are_both_kept()
    {
        TranscriptWord[] words =
        [
            .. Spoken(0, "Now we run tests."),
            .. Spoken(2, "Now we run the whole application."),
        ];

        Assert.Empty(RoughCutEngine.Propose("take-1", new Transcript { Words = [.. words] }, [], 4.4));
    }
}
