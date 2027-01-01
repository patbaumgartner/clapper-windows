using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;
using PatBaumgartner.Clapper.Core.Export;
using Xunit;

namespace PatBaumgartner.Clapper.Core.Tests;

public class CaptionBuilderTests
{
    private static Transcript Words(params (double Start, double End, string Text)[] words) =>
        new() { Words = [.. words.Select(w => new TranscriptWord { Start = w.Start, End = w.End, Text = w.Text })] };

    [Fact]
    public void Cut_words_disappear_and_the_rest_moves_with_the_picture()
    {
        var transcript = Words((0, 1, "Hello"), (1, 1.5, "um"), (1.5, 2.5, "world."), (12, 13, "Built."));
        RenderSegment[] segments =
        [
            new("take-1", 0, 1, 1),
            new("take-1", 1.5, 4, 1),
            new("take-1", 4, 12, 4),
            new("take-1", 12, 14, 1),
        ];

        var cues = CaptionBuilder.Build(transcript, segments);

        Assert.Equal(["Hello world.", "Built."], cues.Select(c => c.Text));
        Assert.Equal((0, 2), (cues[0].Start, cues[0].End));
        Assert.Equal((5.5, 6.5), (cues[1].Start, cues[1].End)); // 1 + 2.5 + 8/4
    }

    [Fact]
    public void Long_speech_is_split_into_readable_cues_that_never_overlap()
    {
        var transcript = Words([.. Enumerable.Range(0, 60).Select(i => (i * 0.3, i * 0.3 + 0.3, $"word{i}"))]);

        var cues = CaptionBuilder.Build(transcript, [new RenderSegment("take-1", 0, 30, 1)]);

        Assert.All(cues, c => Assert.InRange(c.Text.Length, 1, 64));
        Assert.All(cues, c => Assert.InRange(c.End - c.Start, 0.1, 5.01));
        Assert.All(cues.Zip(cues.Skip(1)), pair => Assert.True(pair.First.End <= pair.Second.Start));
        Assert.Equal(60, cues.Sum(c => c.Text.Split(' ').Length));
    }

    [Fact]
    public void Srt_and_vtt_use_their_own_formats()
    {
        CaptionCue[] cues = [new(3661.5, 3662, "a < b & c")];

        Assert.Equal("1\n01:01:01,500 --> 01:01:02,000\na < b & c\n\n", CaptionBuilder.ToSrt(cues));
        Assert.Equal("WEBVTT\n\n01:01:01.500 --> 01:01:02.000\na &lt; b &amp; c\n\n", CaptionBuilder.ToVtt(cues));
    }
}
