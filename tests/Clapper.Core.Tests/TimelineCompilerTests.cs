using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;
using Xunit;

namespace PatBaumgartner.Clapper.Core.Tests;

public class TimelineCompilerTests
{
    private static EditProposal Edit(EditKind kind, double start, double end, string takeId = "take-1", EditStatus status = EditStatus.Accepted, double? speed = null, EditRegion? region = null, string? text = null) => new()
    {
        Id = $"{kind}-{start}",
        TakeId = takeId,
        Kind = kind,
        Start = start,
        End = end,
        Status = status,
        Speed = speed,
        Region = region,
        Text = text,
    };

    [Fact]
    public void No_edits_produces_one_passthrough_segment()
    {
        var segments = TimelineCompiler.Compile("take-1", 100.0, []);

        var segment = Assert.Single(segments);
        Assert.Equal(0.0, segment.SourceStart);
        Assert.Equal(100.0, segment.SourceEnd);
        Assert.Equal(1.0, segment.Speed);
        Assert.Null(segment.Zoom);
        Assert.Null(segment.Blurs);
    }

    [Fact]
    public void Cut_splits_the_take_in_two()
    {
        var segments = TimelineCompiler.Compile("take-1", 100.0, [Edit(EditKind.Cut, 40, 50)]);

        Assert.Equal(2, segments.Count);
        Assert.Equal((0.0, 40.0), (segments[0].SourceStart, segments[0].SourceEnd));
        Assert.Equal((50.0, 100.0), (segments[1].SourceStart, segments[1].SourceEnd));
    }

    [Fact]
    public void Cut_at_the_edges_trims_head_and_tail()
    {
        var segments = TimelineCompiler.Compile("take-1", 100.0,
        [
            Edit(EditKind.Cut, 0, 5),
            Edit(EditKind.Cut, 95, 100),
        ]);

        var segment = Assert.Single(segments);
        Assert.Equal(5.0, segment.SourceStart);
        Assert.Equal(95.0, segment.SourceEnd);
    }

    [Fact]
    public void SpeedUp_marks_the_segment_faster()
    {
        var segments = TimelineCompiler.Compile("take-1", 100.0, [Edit(EditKind.SpeedUp, 10, 30, speed: 4.0)]);

        Assert.Equal(3, segments.Count);
        Assert.Equal(1.0, segments[0].Speed);
        Assert.Equal(4.0, segments[1].Speed);
        Assert.Equal((10.0, 30.0), (segments[1].SourceStart, segments[1].SourceEnd));
        Assert.Equal(1.0, segments[2].Speed);
        Assert.Equal(5.0, segments[1].OutputDuration, 3); // 20s source at 4x
    }

    [Fact]
    public void Zoom_attaches_the_region()
    {
        var region = new EditRegion(0.1, 0.2, 0.5, 0.4);
        var segments = TimelineCompiler.Compile("take-1", 100.0, [Edit(EditKind.Zoom, 10, 20, region: region)]);

        Assert.Equal(3, segments.Count);
        Assert.Equal(new ZoomWindow(region, 10, 20), segments[1].Zoom);
        Assert.Null(segments[0].Zoom);
    }

    [Fact]
    public void Blur_attaches_the_region()
    {
        var region = new EditRegion(0.0, 0.0, 0.3, 0.2);
        var segments = TimelineCompiler.Compile("take-1", 100.0, [Edit(EditKind.Blur, 10, 20, region: region)]);

        Assert.Equal(3, segments.Count);
        Assert.Equal([region], segments[1].Blurs!);
    }

    [Fact]
    public void Overlapping_cut_and_speedup_resolve_by_interval()
    {
        // Speed up 10..30, but cut 25..35: the result must not contain the cut part.
        var segments = TimelineCompiler.Compile("take-1", 100.0,
        [
            Edit(EditKind.SpeedUp, 10, 30, speed: 4.0),
            Edit(EditKind.Cut, 25, 35),
        ]);

        Assert.DoesNotContain(segments, s => s.SourceEnd > 25 && s.SourceStart < 35 && s.SourceStart >= 25 && s.SourceStart < 35);
        var fast = segments.First(s => s.Speed == 4.0);
        Assert.Equal((10.0, 25.0), (fast.SourceStart, fast.SourceEnd));
    }

    [Fact]
    public void Edits_from_other_takes_are_ignored()
    {
        var segments = TimelineCompiler.Compile("take-1", 100.0, [Edit(EditKind.Cut, 40, 50, takeId: "take-2")]);

        var segment = Assert.Single(segments);
        Assert.Equal(0.0, segment.SourceStart);
        Assert.Equal(100.0, segment.SourceEnd);
    }

    [Fact]
    public void Rejected_edits_are_ignored()
    {
        var segments = TimelineCompiler.Compile("take-1", 100.0, [Edit(EditKind.Cut, 40, 50, status: EditStatus.Rejected)]);

        Assert.Single(segments);
    }

    [Fact]
    public void Proposed_edits_are_ignored()
    {
        var segments = TimelineCompiler.Compile("take-1", 100.0, [Edit(EditKind.Cut, 40, 50, status: EditStatus.Proposed)]);

        Assert.Single(segments);
    }

    [Fact]
    public void Chapters_are_extracted_in_time_order()
    {
        var chapters = TimelineCompiler.CompileChapters(
        [
            Edit(EditKind.Chapter, 50, 50, text: "Second"),
            Edit(EditKind.Chapter, 10, 10, text: "First"),
            Edit(EditKind.Chapter, 30, 30, text: "   "), // blank titles are dropped
        ]);

        Assert.Equal(2, chapters.Count);
        Assert.Equal("First", chapters[0].Title);
        Assert.Equal(10, chapters[0].At);
        Assert.Equal("Second", chapters[1].Title);
    }

    [Fact]
    public void Adjacent_identical_segments_are_merged()
    {
        // Two cuts next to each other leave one middle segment; a speedup split by nothing stays whole.
        var segments = TimelineCompiler.Compile("take-1", 100.0,
        [
            Edit(EditKind.SpeedUp, 10, 20, speed: 2.0),
            Edit(EditKind.SpeedUp, 20, 30, speed: 2.0),
        ]);

        var fast = Assert.Single(segments, s => s.Speed == 2.0);
        Assert.Equal((10.0, 30.0), (fast.SourceStart, fast.SourceEnd));
    }

    // ---------------------------------------------------------------- chapter mapping

    [Fact]
    public void MapToOutputTime_passes_through_when_nothing_was_cut()
    {
        var segments = TimelineCompiler.Compile("take-1", 100.0, []);

        Assert.Equal(0.0, TimelineCompiler.MapToOutputTime(segments, 0));
        Assert.Equal(42.5, TimelineCompiler.MapToOutputTime(segments, 42.5), 3);
        Assert.Equal(100.0, TimelineCompiler.MapToOutputTime(segments, 100), 3);
    }

    [Fact]
    public void MapToOutputTime_shifts_by_earlier_cuts()
    {
        // Cut 10..20: everything after 20 lands 10s earlier in the output.
        var segments = TimelineCompiler.Compile("take-1", 100.0, [Edit(EditKind.Cut, 10, 20)]);

        Assert.Equal(5.0, TimelineCompiler.MapToOutputTime(segments, 5), 3);
        Assert.Equal(10.0, TimelineCompiler.MapToOutputTime(segments, 20), 3); // the cut boundary
        Assert.Equal(40.0, TimelineCompiler.MapToOutputTime(segments, 50), 3);
    }

    [Fact]
    public void MapToOutputTime_compresses_inside_speedups()
    {
        // Speed up 20..40 at 4x: 20s of source becomes 5s of output.
        var segments = TimelineCompiler.Compile("take-1", 100.0, [Edit(EditKind.SpeedUp, 20, 40, speed: 4.0)]);

        Assert.Equal(20.0, TimelineCompiler.MapToOutputTime(segments, 20), 3);
        Assert.Equal(22.5, TimelineCompiler.MapToOutputTime(segments, 30), 3); // 10s in at 4x => +2.5s
        Assert.Equal(25.0, TimelineCompiler.MapToOutputTime(segments, 40), 3);
        // 90s: 20s normal + 5s (the 20s speed-up at 4x) + 50s normal = 75s of output.
        Assert.Equal(75.0, TimelineCompiler.MapToOutputTime(segments, 90), 3);
    }

    [Fact]
    public void MapToOutputTime_lands_cut_away_chapters_on_the_cut_boundary()
    {
        // A chapter at 15s inside a 10..20 cut must land where the cut ends, not into missing footage.
        var segments = TimelineCompiler.Compile("take-1", 100.0, [Edit(EditKind.Cut, 10, 20)]);

        Assert.Equal(10.0, TimelineCompiler.MapToOutputTime(segments, 15), 3);
    }

    [Fact]
    public void MapChapters_prepends_Start_when_the_first_chapter_is_not_at_zero()
    {
        var segments = TimelineCompiler.Compile("take-1", 100.0, []);
        var chapters = new List<(double At, string Title)> { (30, "The build"), (60, "Wrap-up") };

        var mapped = TimelineCompiler.MapChaptersToOutput(segments, chapters);

        Assert.Equal(3, mapped.Count);
        Assert.Equal((0.0, "Start"), mapped[0]);
        Assert.Equal((30.0, "The build"), mapped[1]);
        Assert.Equal((60.0, "Wrap-up"), mapped[2]);
    }

    [Fact]
    public void MapChapters_drops_chapters_that_collapse_onto_the_same_moment()
    {
        // Cut 10..20 swallows a chapter at 15; it lands on 10, next to the chapter already at 20→10.
        var segments = TimelineCompiler.Compile("take-1", 100.0, [Edit(EditKind.Cut, 10, 20)]);
        var chapters = new List<(double At, string Title)> { (0, "Intro"), (15, "Swallowed"), (20, "After") };

        var mapped = TimelineCompiler.MapChaptersToOutput(segments, chapters);

        Assert.Equal(2, mapped.Count);
        Assert.Equal("Intro", mapped[0].Title);
        Assert.Equal("After", mapped[1].Title);
        Assert.Equal(10.0, mapped[1].At, 3);
    }

    [Fact]
    public void Two_blurs_at_the_same_time_are_both_kept()
    {
        var key = new EditRegion(0.1, 0.1, 0.2, 0.05);
        var password = new EditRegion(0.6, 0.6, 0.2, 0.05);

        var segments = TimelineCompiler.Compile("take-1", 30, [
            Edit(EditKind.Blur, 0, 20, region: key),
            Edit(EditKind.Blur, 10, 30, region: password),
        ]);

        Assert.Equal([1, 2, 1], segments.Select(s => s.Blurs!.Count));
        Assert.Equal([key, password], segments[1].Blurs!);
    }

    [Fact]
    public void A_zoom_split_by_a_cut_keeps_its_whole_window_in_every_piece()
    {
        var region = new EditRegion(0, 0, 0.5, 0.5);
        var segments = TimelineCompiler.Compile("take-1", 30, [
            Edit(EditKind.Zoom, 5, 25, region: region),
            Edit(EditKind.Cut, 10, 12),
        ]);

        Assert.All(segments.Where(s => s.Zoom is not null), s => Assert.Equal((5.0, 25.0), (s.Zoom!.Start, s.Zoom.End)));
        Assert.Equal(2, segments.Count(s => s.Zoom is not null));
    }

    [Fact]
    public void No_chapters_in_means_no_chapters_out() =>
        Assert.Empty(TimelineCompiler.MapChaptersToOutput([new RenderSegment("take-1", 0, 10, 1)], []));
}
