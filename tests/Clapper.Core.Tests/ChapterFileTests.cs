using PatBaumgartner.Clapper.Core.Export;
using Xunit;

namespace PatBaumgartner.Clapper.Core.Tests;

public class ChapterFileTests
{
    [Fact]
    public void BuildContent_writes_ffmetadata_with_millisecond_times()
    {
        var chapters = new List<(double At, string Title)>
        {
            (0, "Intro"),
            (5.5, "The build"),
        };

        var content = ChapterFile.BuildContent(chapters, 14.3);

        Assert.StartsWith(";FFMETADATA1", content);
        Assert.Contains("TIMEBASE=1/1000", content);
        Assert.Contains("START=0", content);
        Assert.Contains("END=5500", content); // ends where the next chapter begins
        Assert.Contains("title=Intro", content);
        Assert.Contains("START=5500", content);
        Assert.Contains("END=14300", content); // last chapter runs to the end
        Assert.Contains("title=The build", content);
    }

    [Fact]
    public void BuildContent_sorts_unordered_input_and_skips_blanks_and_duplicates()
    {
        var chapters = new List<(double At, string Title)>
        {
            (10, "Later"),
            (0, "Intro"),
            (5, "   "),       // blank title: skipped
            (5, "Middle"),
            (5, "Same time"), // duplicate start after Middle: skipped
            (20, "Wrap-up"),
        };

        var path = Path.Combine(Path.GetTempPath(), "clapper-chapters-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            ChapterFile.Write(path, chapters, 30);
            var readBack = ChapterFile.Read(path);

            Assert.Equal(
                [(0.0, "Intro"), (5.0, "Middle"), (10.0, "Later"), (20.0, "Wrap-up")],
                readBack);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void BuildContent_sanitizes_multiline_titles()
    {
        var content = ChapterFile.BuildContent([(0, "Line one\nLine\ttwo")], 10);

        Assert.DoesNotContain("\nLine", content); // the title itself must stay on one line
        Assert.Contains("title=Line one Line two", content);
    }

    [Fact]
    public void Read_round_trips_what_BuildContent_writes()
    {
        var path = Path.Combine(Path.GetTempPath(), "clapper-chapters-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            var chapters = new List<(double At, string Title)>
            {
                (0, "Intro"),
                (5.5, "The build"),
                (12, "Wrap-up"),
            };

            ChapterFile.Write(path, chapters, 14.3);
            var readBack = ChapterFile.Read(path);

            Assert.Equal(3, readBack.Count);
            Assert.Equal((0.0, "Intro"), readBack[0]);
            Assert.Equal((5.5, "The build"), readBack[1]);
            Assert.Equal((12.0, "Wrap-up"), readBack[2]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Write_emits_utf8_without_bom()
    {
        // ffmpeg's metadata parser chokes on a BOM; this is a real-world failure mode.
        var path = Path.Combine(Path.GetTempPath(), "clapper-chapters-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            ChapterFile.Write(path, [(0, "Äh — Intro")], 10);
            var bytes = File.ReadAllBytes(path);

            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "file must not start with a UTF-8 BOM");
            Assert.Contains("Äh", ChapterFile.Read(path)[0].Title);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Titles_with_characters_ffmetadata_reserves_come_back_unchanged()
    {
        const string title = @"C#; a=b \ done";
        var path = Path.GetTempFileName();
        try
        {
            ChapterFile.Write(path, [(0, title)], 10);
            Assert.Contains(@"title=C\#\; a\=b \\ done", File.ReadAllText(path));
            Assert.Equal(title, Assert.Single(ChapterFile.Read(path)).Title);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
