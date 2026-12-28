using Clapper.Core.Domain;
using Clapper.Core.Editing;
using Xunit;

namespace Clapper.Core.Tests;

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
        Assert.Null(segment.Blur);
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
        Assert.Equal(region, segments[1].Zoom);
        Assert.Null(segments[0].Zoom);
    }

    [Fact]
    public void Blur_attaches_the_region()
    {
        var region = new EditRegion(0.0, 0.0, 0.3, 0.2);
        var segments = TimelineCompiler.Compile("take-1", 100.0, [Edit(EditKind.Blur, 10, 20, region: region)]);

        Assert.Equal(3, segments.Count);
        Assert.Equal(region, segments[1].Blur);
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
}