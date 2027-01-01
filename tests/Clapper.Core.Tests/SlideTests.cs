using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Runtime;
using PatBaumgartner.Clapper.Core.Slides;
using PatBaumgartner.Clapper.Core.Storage;
using Xunit;

namespace PatBaumgartner.Clapper.Core.Tests;

public sealed class SlideTests
{
    private const int Width = 128;
    private const int Height = 72;

    /// <summary>A white slide with lines of text, each given by its row; the same seed gives the same words.</summary>
    private static byte[] Slide(int seed, int lines, byte background = 240, int cursor = -1)
    {
        var picture = new byte[Width * Height];
        Array.Fill(picture, background);
        var random = new Random(seed);
        for (var line = 0; line < lines; line++)
        {
            for (var x = 8; x < 100; x++)
            {
                for (var y = 0; y < 4; y++)
                {
                    picture[((8 + (line * 9) + y) * Width) + x] = (byte)(random.Next(3) > 0 ? background : 255 - background);
                }
            }
        }

        for (var i = 0; cursor >= 0 && i < 9; i++)
        {
            picture[((40 + (i / 3)) * Width) + cursor + (i % 3)] = 0;
        }

        return picture;
    }

    private static IEnumerable<byte[]> Show(byte[] slide, int pictures) => Enumerable.Repeat(slide, pictures);

    [Fact]
    public void A_new_slide_is_found_when_the_old_one_is_gone() =>
        Assert.Equal([0, 10, 20], SlideDetector.Find([.. Show(Slide(1, 3), 20), .. Show(Slide(2, 5), 20), .. Show(Slide(3, 2), 20)], 2));

    [Fact]
    public void Points_that_appear_and_the_mouse_do_not_make_a_new_slide() =>
        Assert.Equal([0, 20],
            SlideDetector.Find([.. Show(Slide(1, 2), 10), .. Show(Slide(1, 3), 10), .. Show(Slide(1, 5, cursor: 30), 10), .. Show(Slide(1, 6, cursor: 90), 10), .. Show(Slide(2, 6), 10)], 2));

    [Fact]
    public void A_slow_transition_is_one_slide_and_a_moving_one_counts_too()
    {
        var (from, to) = (Slide(1, 4), Slide(2, 4));
        var fade = Enumerable.Range(1, 4).Select(i => from.Zip(to, (a, b) => (byte)(a + ((b - a) * i / 5))).ToArray());
        Assert.Equal(2, SlideDetector.Find([.. Show(from, 20), .. fade, .. Show(to, 20)], 2).Count);

        var random = new Random(4);
        var moving = Enumerable.Range(0, 20).Select(_ => { var p = new byte[Width * Height]; random.NextBytes(p); return p; });
        Assert.Equal([0, 10], SlideDetector.Find([.. Show(from, 20), .. moving], 2).Take(2));
    }

    [Fact]
    public void Another_background_is_another_slide() =>
        Assert.Equal([0, 5], SlideDetector.Find([.. Show(Slide(1, 0), 10), .. Show(Slide(1, 0, background: 20), 10)], 2));

    [Fact]
    public void Slides_that_were_only_passed_get_no_chapter()
    {
        Assert.Equal([(0, 30), (34, 60)], SlideChapters.Longer([0, 30, 32, 34], 60));
        Assert.Equal([(0, 60)], SlideChapters.Longer([0, 3], 60));
        Assert.Empty(SlideChapters.Longer([0], 5));
    }

    [Fact]
    public void Slides_are_called_by_their_title_and_go_on_under_the_same_one() =>
        Assert.Equal([(0, 40, "Scrum"), (40, 60, "Slide 3"), (60, 80, "Kanban")],
            SlideChapters.Name([(0, 20), (20, 40), (40, 60), (60, 80)], ["Scrum", "SCRUM", null, "Kanban"]));

    [Fact]
    public void The_title_is_the_largest_text_at_the_top()
    {
        var titles = SlideTitles.Parse(
            "0000\t20\t18\t1080\tZHAW School of Engineering\r\n0000\t145\t82\t1080\tScrum in one  picture\r\n0000\t516\t38\t1080\tBacklog\r\n0000\t900\t120\t1080\tDONE\r\n"
            + "0001\t100\t60\t1080\tA title that\r\n0001\t175\t66\t1080\tneeds two lines\r\n0002\t100\t60\t1080\t42\r\nnonsense\r\n");

        Assert.Equal(["Scrum in one picture", "A title that needs two lines"], titles.OrderBy(t => t.Key).Select(t => t.Value));
    }

    [SkippableFact]
    public void A_take_with_slides_gets_a_chapter_for_each_and_keeps_what_was_decided()
    {
        Skip.If(ToolLocator.Find("ffmpeg") is null, "ffmpeg is not installed");
        var root = Directory.CreateTempSubdirectory("clapper-slide-tests-").FullName;
        try
        {
            var store = new ProjectStore(root);
            var project = store.CreateProject("Lecture");
            var take = store.CreateTake(project.Id, "Week 1");
            (take.VideoFile, take.DurationSeconds) = ("video.mp4", 36);
            store.SaveTake(project.Id, take);
            var video = Path.Combine(store.TakeDirectory(project.Id, take.Id), "video.mp4");
            var made = new ProcessRunner().Run(ToolLocator.Ffmpeg,
            [
                "-y", "-f", "lavfi", "-i", "color=white:s=640x360:r=10:d=36", "-vf",
                "drawbox=40:40:400:40:black:fill:enable='lt(t,12)',drawbox=40:120:300:30:gray:fill:enable='between(t,5,12)',"
                + "drawbox=200:200:380:60:0x003366:fill:enable='between(t,12,24)',drawbox=60:60:120:240:0x993300:fill:enable='gte(t,24)'",
                "-c:v", "libx264", "-preset", "ultrafast", video,
            ]);
            Assert.True(made.Success, made.StdErr);

            var slides = new SlideChapters(new ProcessRunner());
            var chapters = slides.Suggest(store, project.Id, take);
            Assert.Equal(3, chapters.Count);
            Assert.Equal([0, 12, 24], chapters.Select(c => Math.Round(c.Start)));
            Assert.All(chapters, c => Assert.Equal((EditKind.Chapter, EditStatus.Proposed), (c.Kind, c.Status)));
            Assert.All(chapters, c => Assert.StartsWith("slide-", c.Id));

            store.SetProposalStatus(project.Id, chapters[1].Id, EditStatus.Accepted);
            Assert.Equal(2, slides.Suggest(store, project.Id, take).Count);
            Assert.Equal(3, store.ListProposals(project.Id).Count);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
