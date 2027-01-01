using System.Text.RegularExpressions;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;
using PatBaumgartner.Clapper.Core.Export;
using PatBaumgartner.Clapper.Core.Runtime;
using PatBaumgartner.Clapper.Core.Storage;
using Xunit;

namespace PatBaumgartner.Clapper.Core.Tests;

public sealed class HandoutTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("clapper-handout-tests-").FullName;
    private readonly ProcessRunner _runner = new();
    private readonly ProjectStore _store;
    private readonly Project _project;

    public HandoutTests()
    {
        _store = new ProjectStore(_root);
        _project = _store.CreateProject("Software <Architecture>");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>One word per second, each 0.8 s long; "-" is a second of silence.</summary>
    private static Transcript Say(string text, string language = "en") => new()
    {
        Language = language,
        Words = [.. text.Split(' ').Select((word, i) => new TranscriptWord { Start = i, End = i + 0.8, Text = word }).Where(w => w.Text != "-")],
    };

    private static IReadOnlyList<HandoutSection> Sections(Transcript? said, double duration, (double, string)[] chapters, params (double Start, double End)[] cuts) =>
        Handout.Sections(said, TimelineCompiler.Compile("t", duration, cuts.Select(c =>
            new EditProposal { TakeId = "t", Kind = EditKind.Cut, Start = c.Start, End = c.End, Status = EditStatus.Accepted })), [.. chapters.Select(c => (c.Item1, c.Item1, c.Item2))]);

    [Fact]
    public void Every_slide_gets_its_words_and_a_picture_from_shortly_before_it_goes()
    {
        var sections = Sections(Say("Welcome to all. Ports are open. Bye."), 20, [(0, "Hello"), (3, "Ports")]);

        Assert.Equal(["Hello", "Ports"], sections.Select(s => s.Title));
        Assert.Equal(["Welcome to all."], sections[0].Paragraphs);
        Assert.Equal(["Ports are open. Bye."], sections[1].Paragraphs);
        Assert.Equal([(0, 1.5), (3, 18.5)], sections.Select(s => (s.At, s.PictureAt)));
    }

    [Fact]
    public void What_was_cut_is_neither_written_nor_shown()
    {
        // "Um," is cut, then a whole slide, then the end of the last one.
        var sections = Sections(Say("Um, we start. Wrong slide here. Ports are open."), 30, [(0, "Hello"), (3, "Wrong"), (6, "Ports")], (0, 0.9), (3, 6), (12, 30));

        Assert.Equal(["Hello", "Ports"], sections.Select(s => s.Title));
        Assert.Equal(["We start."], sections[0].Paragraphs);
        Assert.Equal(["Ports are open."], sections[1].Paragraphs);
        Assert.Equal(2.1, sections[1].At, 3); // in the time of the finished video
        Assert.Equal(10.5, sections[1].PictureAt, 3);
    }

    [Fact]
    public void A_sentence_belongs_to_the_slide_that_is_there_for_most_of_it() =>
        Assert.Equal([["Hello."], ["Here you see ports."]],
            Sections(Say("Hello. Here you see ports."), 20, [(0, "A"), (2, "B")]).Select(s => s.Paragraphs));

    [Fact]
    public void Without_chapters_it_is_one_part_and_what_comes_before_the_first_has_no_name()
    {
        Assert.Null(Assert.Single(Sections(Say("Hello."), 20, [])).Title);
        Assert.Equal([null, "Ports"], Sections(Say("Hello."), 20, [(5, "Ports")]).Select(s => s.Title));
        Assert.Empty(Sections(Say("Hello."), 20, [], (0, 20)));
        Assert.Empty(Assert.Single(Sections(null, 20, [])).Paragraphs);
    }

    [Fact]
    public void The_picture_shows_the_slide_of_the_chapter_and_not_one_that_was_only_passed()
    {
        var segments = TimelineCompiler.Compile("t", 40, []);
        Assert.Equal([10.5, 38.5], Handout.Sections(null, segments, [(0, 12, "Why"), (18, 40, "How")]).Select(s => s.PictureAt));
        Assert.Equal([16.5, 38.5], Handout.Sections(null, segments, [(0, 0, "By hand"), (18, 18, "How")]).Select(s => s.PictureAt));
    }

    [Fact]
    public void A_long_pause_begins_a_paragraph() =>
        Assert.Equal(["One. Two.", "Three."], Assert.Single(Sections(Say("One. Two. - - Three."), 20, [])).Paragraphs);

    [Fact]
    public void The_page_shows_text_as_text_and_loads_nothing()
    {
        var html = Handout.ToHtml("A & B", "ar", [new("<script>alert(1)</script>", 3725, 0, ["1 < 2 \"ok\""])], [[1, 2, 3]]);

        Assert.DoesNotContain("<script", html);
        Assert.Contains("<html lang=\"ar\" dir=\"rtl\">", html);
        Assert.Contains("1 &lt; 2 &quot;ok&quot;", html);
        Assert.Contains("<time>1:02:05</time>", html);
        Assert.Contains("default-src 'none'", html);
        Assert.DoesNotContain("http://", html);
        Assert.DoesNotContain("https://", html);
        Assert.Contains("<html>", Handout.ToHtml("A", "\"><b>", [], []));
    }

    private TakeMeta Record(string title, string picture, Transcript? said)
    {
        var take = _store.CreateTake(_project.Id, title);
        (take.DurationSeconds, take.VideoFile, take.SourceWidth, take.SourceHeight) = (8, "video.mp4", 1600, 900);
        _store.SaveTake(_project.Id, take);
        var made = _runner.Run(ToolLocator.Ffmpeg, ["-y", "-v", "error", "-f", "lavfi", "-i", picture, "-pix_fmt", "yuv420p", Path.Combine(_store.TakeDirectory(_project.Id, take.Id), "video.mp4")]);
        Assert.True(made.Success, made.StdErr);
        if (said is not null)
        {
            _store.SaveTranscript(_project.Id, take.Id, said);
        }

        return take;
    }

    private void Accept(TakeMeta take, EditKind kind, double start, double end, EditRegion? region = null, string? text = null)
    {
        var id = $"edit-{Guid.NewGuid():N}";
        _store.SaveProposal(_project.Id, new EditProposal { Id = id, TakeId = take.Id, Kind = kind, Start = start, End = end, Region = region, Text = text });
        _store.SetProposalStatus(_project.Id, id, EditStatus.Accepted);
    }

    /// <summary>The pictures of a page as grey pixels, with their width.</summary>
    private List<(byte[] Pixels, int Width)> Pictures(string html)
    {
        var pictures = new List<(byte[], int)>();
        foreach (Match match in Regex.Matches(html, "base64,([^\"]+)"))
        {
            var (jpg, raw) = (Path.Combine(_root, "p.jpg"), Path.Combine(_root, "p.raw"));
            File.WriteAllBytes(jpg, Convert.FromBase64String(match.Groups[1].Value));
            Assert.True(_runner.Run(ToolLocator.Ffmpeg, ["-y", "-v", "error", "-i", jpg, "-pix_fmt", "gray", "-f", "rawvideo", raw]).Success);
            pictures.Add((File.ReadAllBytes(raw), new FfmpegExporter(_runner).Probe(jpg).Width));
        }

        return pictures;
    }

    [SkippableFact]
    public void What_is_hidden_in_the_video_is_hidden_in_the_handout()
    {
        Skip.If(ToolLocator.Find("ffmpeg") is null, "ffmpeg is not installed");
        // Black and white columns of four pixels, about the strokes of text: what can still be read has contrast.
        var take = Record("Week 5", "color=c=black:s=1600x900:r=10:d=8,geq=lum='255*mod(floor(X/4),2)':cb=128:cr=128", Say("Hello all. This is my key."));
        Accept(take, EditKind.Chapter, 4, 4, text: "Key");
        Accept(take, EditKind.Blur, 4, 8, new EditRegion(0.25, 0.25, 0.5, 0.5));

        var result = new HandoutService(new FfmpegExporter(_runner), new PdfPrinter(_runner, browser: null)).Write(_store, _project.Id, [take.Id]);

        Assert.Equal((2, 0), (result.SectionCount, result.Warnings.Count));
        Assert.StartsWith(Path.GetFullPath(_store.ExportsDirectory(_project.Id)), result.OutputPath);
        var pictures = Pictures(File.ReadAllText(result.OutputPath));
        Assert.Equal([1280, 1280], pictures.Select(p => p.Width));
        Assert.True(Contrast(pictures[0]) > 150, "nothing was hidden yet");
        Assert.True(Contrast(pictures[1]) < 60, "the hidden area can be seen");

        static int Contrast((byte[] Pixels, int Width) picture)
        {
            var row = picture.Pixels.AsSpan((360 * picture.Width) + 400, 480).ToArray(); // in the middle of the area
            return row.Max() - row.Min();
        }
    }

    [SkippableFact]
    public void Several_takes_become_one_handout()
    {
        Skip.If(ToolLocator.Find("ffmpeg") is null, "ffmpeg is not installed");
        var first = Record("Part one", "color=c=white:s=640x360:r=10:d=8", Say("First part."));
        var second = Record("Part two", "color=c=black:s=640x360:r=10:d=8", said: null);
        Accept(first, EditKind.Cut, 5, 8);
        var service = new HandoutService(new FfmpegExporter(_runner), new PdfPrinter(_runner, browser: null));

        var html = File.ReadAllText(service.Write(_store, _project.Id, takeIds: null).OutputPath);

        Assert.Contains("<h1>Software &lt;Architecture&gt;</h1>", html);
        Assert.Contains("Part two <time>0:05</time>", html);
        Assert.Equal([true, false], Pictures(html).Select(p => p.Pixels[0] > 128));
        Assert.Contains("Part two", Assert.Single(service.Write(_store, _project.Id, takeIds: null).Warnings));

        Assert.Contains("spoken text", Assert.Throws<InvalidOperationException>(() => service.Write(_store, _project.Id, [second.Id])).Message);
        Assert.Contains(".html", Assert.Throws<InvalidOperationException>(() => service.Write(_store, _project.Id, [first.Id], Path.Combine(_root, "notes.docx"))).Message);
        Accept(first, EditKind.Cut, 0, 8);
        Assert.Contains("nothing left", Assert.Throws<InvalidOperationException>(() => service.Write(_store, _project.Id, [first.Id])).Message);
    }

    [SkippableFact]
    public void The_handout_is_a_pdf_when_a_browser_can_print_it()
    {
        Skip.If(ToolLocator.Find("ffmpeg") is null, "ffmpeg is not installed");
        var printer = new PdfPrinter(_runner);
        Skip.IfNot(printer.IsAvailable, "no browser is installed");
        var take = Record("Week 5", "color=c=white:s=640x360:r=10:d=8", Say("Hello all."));

        var path = new HandoutService(new FfmpegExporter(_runner), printer).Write(_store, _project.Id, [take.Id]).OutputPath;

        Assert.EndsWith(".pdf", path);
        Assert.Equal("%PDF"u8.ToArray(), File.ReadAllBytes(path)[..4]);
    }

    [SkippableFact]
    public void A_browser_that_fails_still_leaves_a_page_to_read()
    {
        Skip.If(ToolLocator.Find("ffmpeg") is null, "ffmpeg is not installed");
        var take = Record("Week 5", "color=c=white:s=640x360:r=10:d=8", Say("Hello all."));
        var service = new HandoutService(new FfmpegExporter(_runner), new PdfPrinter(_runner, ToolLocator.Ffmpeg)); // starts, but prints nothing

        var result = service.Write(_store, _project.Id, [take.Id]);

        Assert.Contains("<p>Hello all.</p>", File.ReadAllText(result.OutputPath));
        Assert.Contains("web page", Assert.Single(result.Warnings));
        var asked = Path.Combine(_root, "notes.pdf");
        Assert.Throws<InvalidOperationException>(() => service.Write(_store, _project.Id, [take.Id], asked));
        Assert.False(File.Exists(asked));
    }
}
