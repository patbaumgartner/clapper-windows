using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;
using PatBaumgartner.Clapper.Core.Export;
using Xunit;

namespace PatBaumgartner.Clapper.Core.Tests;

public class TakeJoinTests
{
    [Fact]
    public void Without_chapters_each_take_is_one_with_its_title()
    {
        var chapters = TakeJoin.Chapters([Span("Setup", 10), Span(" ", 5.5), Span("Deploy", 20)]);

        Assert.Equal([(0, "Setup"), (10, "Take 2"), (15.5, "Deploy")], chapters);
    }

    [Fact]
    public void Chapters_somebody_made_move_with_their_take_and_stay_alone()
    {
        var chapters = TakeJoin.Chapters([
            Span("One", 10, chapters: [(4, "Build")]),
            Span("Two", 20),
            Span("Three", 10, chapters: [(0, "Deploy"), (6, "Wrap-up")]),
        ]);

        Assert.Equal([(0, "Start"), (4, "Build"), (30, "Deploy"), (36, "Wrap-up")], chapters);
    }

    [Fact]
    public void Chapters_follow_the_cuts_and_speed_ups_of_their_own_take()
    {
        // 20 s become 10: a cut of 4 s, then 12 s at double speed.
        RenderSegment[] segments = [new("b", 4, 16, 2), new("b", 16, 20, 1)];

        var chapters = TakeJoin.Chapters([
            Span("One", 10, chapters: [(0, "Intro")]),
            new TakeSpan("Two", 10, segments, [(8, "Fast"), (17, "Normal")], []),
        ]);

        Assert.Equal([(0, "Intro"), (12, "Fast"), (17, "Normal")], chapters);
    }

    [Fact]
    public void A_chapter_cut_off_the_end_of_a_take_does_not_name_the_next_one()
    {
        var chapters = TakeJoin.Chapters([
            new TakeSpan("One", 8, [new RenderSegment("a", 0, 8, 1)], [(0, "Intro"), (9, "Bloopers")], []),
            Span("Two", 10),
        ]);

        Assert.Equal([(0, "Intro")], chapters);
    }

    [Fact]
    public void Captions_move_with_their_take_and_end_with_it()
    {
        var captions = TakeJoin.Captions([
            Span("One", 10, captions: [new(1, 2, "first"), new(9.8, 10.5, "last")]),
            Span("Silent", 5),
            Span("Three", 10, captions: [new(0, 1, "next")]),
        ]);

        Assert.Equal([new(1, 2, "first"), new(9.8, 10, "last"), new(15, 16, "next")], captions);
    }

    [Theory]
    [InlineData(3.37, 101)]
    [InlineData(2.0, 60)]
    [InlineData(0.001, 1)]
    public void Parts_last_a_whole_number_of_frames(double seconds, int frames) =>
        Assert.Equal(frames / 30.0, TakeJoin.WholeFrames(seconds, 30), 9);

    [Fact]
    public void A_take_without_sound_is_filled_with_silence_of_its_length()
    {
        var arguments = string.Join(' ', TakeJoin.BuildArguments(
            [new("1.mov", 2, 1), new("2.mov", 3.5, 0), new("3.mov", 1, 2)], "takes.txt", "chapters.txt", ExportProfile.X, "out.mp4"));

        Assert.Contains("anullsrc=r=48000:cl=stereo,atrim=end=3.5[a1]", arguments);
        Assert.Contains("[1:a]pan=stereo|c0=c0|c1=c0", arguments);
        Assert.Contains("[2:a]aresample", arguments); // the silent take is no input of its own
        Assert.Contains("-map_chapters 3", arguments);
        Assert.Contains("-c:v copy", arguments);
    }

    [Fact]
    public void Takes_without_any_sound_stay_without()
    {
        var arguments = TakeJoin.BuildArguments([new("1.mov", 2, 0), new("2.mov", 3, 0)], "takes.txt", null, ExportProfile.X, "out.mp4");

        Assert.DoesNotContain("-filter_complex", arguments);
        Assert.DoesNotContain("-c:a", arguments);
    }

    private static TakeSpan Span(
        string title, double duration, IReadOnlyList<(double At, string Title)>? chapters = null, IReadOnlyList<CaptionCue>? captions = null) =>
        new(title, duration, [new RenderSegment(title, 0, duration, 1)], chapters ?? [], captions ?? []);
}
