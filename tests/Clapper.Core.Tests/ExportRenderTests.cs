using System.Globalization;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;
using PatBaumgartner.Clapper.Core.Export;
using PatBaumgartner.Clapper.Core.Runtime;
using PatBaumgartner.Clapper.Core.Storage;
using Xunit;

namespace PatBaumgartner.Clapper.Core.Tests;

/// <summary>
/// Renders with the real ffmpeg and looks at the pixels. Comparing filter strings cannot tell
/// whether ffmpeg accepts them, or whether the secret is really gone.
/// </summary>
public sealed class ExportRenderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("clapper it's, [a] test ").FullName;
    private readonly ProcessRunner _runner = new();
    private readonly ProjectStore _store;
    private readonly FfmpegExporter _exporter;
    private readonly Project _project;
    private readonly TakeMeta _take;

    public ExportRenderTests()
    {
        _store = new ProjectStore(_root);
        _exporter = new FfmpegExporter(_runner);
        _project = _store.CreateProject("Render");
        _take = _store.CreateTake(_project.Id, "Take");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [SkippableFact]
    public void Title_with_every_special_character_is_drawn()
    {
        UseSource("color=c=black:s=640x360:r=30:d=2");
        Accept(EditKind.Title, 0, 2, text: @"Step 2: it's 100% [C:\dev], a;b %{pts}");

        var frame = Frame(Export(), 1);

        Assert.True(frame.Brightest(0, 700, 1920, 380) > 200, "the title is not visible");
    }

    [SkippableFact]
    public void Two_small_blurs_at_once_both_hide_what_is_under_them()
    {
        // One-pixel black and white columns: any detail left over shows as contrast.
        UseSource("color=c=black:s=1280x720:r=30:d=1,geq=lum='255*mod(X,2)':cb=128:cr=128");
        Accept(EditKind.Blur, 0, 1, new EditRegion(0.1, 0.1, 0.25, 0.03));
        Accept(EditKind.Blur, 0, 1, new EditRegion(0.6, 0.8, 0.25, 0.03));

        var frame = Frame(Export(ExportProfile.X), 0.5);

        Assert.True(frame.Contrast(140, 78, 300, 12) < 40);
        Assert.True(frame.Contrast(780, 582, 300, 12) < 40);
        Assert.True(frame.Contrast(140, 300, 300, 12) > 150, "the rest of the picture must stay sharp");
    }

    [SkippableFact]
    public void Zoom_moves_in_shows_the_region_and_moves_back_out()
    {
        // White only in the lower right quarter.
        UseSource("color=c=black:s=1280x720:r=30:d=6,drawbox=x=640:y=360:w=640:h=360:color=white:t=fill");
        Accept(EditKind.Zoom, 1, 5, new EditRegion(0.5, 0.5, 0.5, 0.5));

        var output = Export(ExportProfile.X);

        Assert.InRange(Frame(output, 0.5).Average(), 55, 75);  // a quarter is white
        Assert.InRange(Frame(output, 1.3).Average(), 76, 240); // on its way
        Assert.True(Frame(output, 3).Average() > 245);         // nothing but the region
        Assert.InRange(Frame(output, 5.8).Average(), 55, 75);
    }

    [SkippableFact]
    public void Camera_bubble_follows_the_cuts_and_survives_a_camera_that_stopped_early()
    {
        UseSource("color=c=black:s=1280x720:r=30:d=6");
        Make("color=c=white:s=640x480:r=30:d=2", "camera.mp4");
        _take.CameraFile = "camera.mp4";
        _store.SaveTake(_project.Id, _take);
        Accept(EditKind.Cut, 1, 3);

        var output = Export(ExportProfile.X, new ExportOptions { Camera = CameraPosition.BottomLeft });

        Assert.Equal(4, _exporter.Probe(output).DurationSeconds!.Value, 0.15);
        var frame = Frame(output, 3.5);
        Assert.True(frame.Average(100, 580, 40, 40) > 240, "the camera is not where it should be");
        Assert.True(frame.Average(1100, 580, 40, 40) < 20, "the other corner must be empty");
    }

    [SkippableFact]
    public void The_camera_moves_grows_and_hides_exactly_as_planned()
    {
        UseCamera("color=c=white:s=640x480:r=30:d=8", 8);
        Place(1, 3, CameraLook.Bubble, CameraMoves.Region(0.3, 0.4, 0.6, 1280, 720));
        Place(3, 5, CameraLook.Hidden);
        Accept(EditKind.Cut, 6, 7);

        var output = Export(ExportProfile.X);

        var plan = _store.LoadPlan(_project.Id);
        var track = CameraTrack.Compile(plan, TimelineCompiler.Compile(_take.Id, _take.DurationSeconds, plan),
            CameraTrack.Corner(right: true, bottom: true, 1280, 720), (1280, 720), (1280, 720));
        foreach (var frame in new[] { 15, 36, 42, 75, 96, 120, 156, 180 })
        {
            var expected = track.CircleAt(frame / 30.0);
            var (x, y, size) = Frame(output, (frame - 0.5) / 30).Disc();
            Assert.Equal(expected.Size, size, 6.0);
            if (size > 0)
            {
                Assert.Equal(expected.CenterX, x, 5.0);
                Assert.Equal(expected.CenterY, y, 5.0);
            }
        }
    }

    [SkippableFact]
    public void The_camera_takes_the_whole_frame_as_often_as_asked()
    {
        UseCamera("color=c=white:s=640x480:r=30:d=9", 9);
        Place(0, 2, CameraLook.Full);
        Place(4, 6, CameraLook.Full);
        Place(7, 9, CameraLook.Full);

        var output = Export(ExportProfile.X);

        Assert.All(new[] { 0.1, 1, 5, 8, 8.9 }, t => Assert.True(Frame(output, t).Average() > 250, $"not full at {t}"));
        Assert.All(new[] { 2.5, 3, 6.5 }, t => Assert.True(Frame(output, t).Average() < 20, $"still full at {t}"));
        Assert.InRange(Frame(output, 4.15).Average(), 60, 200); // fading in
    }

    [SkippableFact]
    public void A_long_lecture_with_a_hundred_moves_and_cuts_renders()
    {
        UseCamera("color=c=white:s=320x240:r=30:d=100", 100);
        for (var i = 0; i < 100; i++)
        {
            Accept(EditKind.Cut, i + 0.1, i + 0.8); // leaves 0.3 s of each second
            Place(i, i + 1, (i % 10) switch { 3 => CameraLook.Full, 7 => CameraLook.Hidden, _ => CameraLook.Bubble },
                CameraMoves.Region(0.2 + 0.006 * i, 0.5, 0.3, 1280, 720));
        }

        var output = Export(ExportProfile.X);

        Assert.Equal(30, _exporter.Probe(output).DurationSeconds!.Value, 0.2);
        Assert.True(Frame(output, 93.4 * 0.3).Average() > 200, "the last full camera is missing");
    }

    [SkippableFact]
    public void A_camera_in_an_upright_video_stays_near_its_edge()
    {
        UseCamera("color=c=white:s=640x480:r=30:d=2", 2);
        Place(0, 2, CameraLook.Bubble, CameraMoves.Region(0, 0, 0.25, 1280, 720));

        var (x, y, size) = Frame(Export(ExportProfile.Shorts), 1).Disc();

        Assert.Equal((135, 135, 270), (x, y, size), new Near(4));
    }

    private sealed class Near(double tolerance) : IEqualityComparer<(double X, double Y, double Size)>
    {
        public bool Equals((double X, double Y, double Size) a, (double X, double Y, double Size) b) =>
            Math.Abs(a.X - b.X) <= tolerance && Math.Abs(a.Y - b.Y) <= tolerance && Math.Abs(a.Size - b.Size) <= tolerance;

        public int GetHashCode((double X, double Y, double Size) value) => 0;
    }

    /// <summary>A black screen and a camera that sees only white, which makes the camera easy to find.</summary>
    private void UseCamera(string camera, double seconds)
    {
        UseSource(string.Create(CultureInfo.InvariantCulture, $"color=c=black:s=1280x720:r=30:d={seconds}"));
        Make(camera, "camera.mp4");
        _take.CameraFile = "camera.mp4";
        _store.SaveTake(_project.Id, _take);
    }

    private void Place(double start, double end, CameraLook look, EditRegion? region = null) =>
        _store.Apply(_project.Id, CameraMoves.Place([], _take.Id, _take.DurationSeconds, start, look, region, end));

    [SkippableFact]
    public void Burned_captions_and_cleaned_voice_render()
    {
        UseSource("color=c=black:s=1280x720:r=30:d=3", withAudio: true);
        _store.SaveTranscript(_project.Id, _take.Id, new Transcript
        {
            Words = [new TranscriptWord { Start = 0.5, End = 2.5, Text = "Hello" }],
        });

        var output = Export(ExportProfile.X, new ExportOptions { Captions = CaptionMode.Burn, CleanVoice = true });

        Assert.True(Frame(output, 1.5).Brightest(300, 560, 680, 150) > 200, "the caption is not visible");
        Assert.True(Frame(output, 0.2).Brightest(300, 560, 680, 150) < 50, "the caption came too early");
        Assert.True(_exporter.Probe(output).HasAudio);
    }

    [SkippableFact]
    public void Blurred_background_fills_a_vertical_video()
    {
        UseSource("color=c=white:s=1280x720:r=30:d=1");

        Assert.True(Frame(Export(ExportProfile.Shorts), 0.5).Average(0, 100, 1080, 200) < 20);
        Assert.True(Frame(Export(ExportProfile.Shorts, new ExportOptions { Background = FrameBackground.Blur }), 0.5).Average(0, 100, 1080, 200) > 180);
    }

    [SkippableFact]
    public void Colors_of_a_bt601_recording_survive_the_export()
    {
        UseSource("color=c=red:s=1280x720:r=30:d=1,format=gbrp,scale=out_color_matrix=bt601:out_range=tv,format=yuv420p,setparams=range=tv:colorspace=smpte170m:color_primaries=bt709:color_trc=bt709");
        Assert.Equal("smpte170m", _exporter.Probe(ExportService.ResolveVideoPath(_store, _project, _take)).ColorSpace);

        var output = Export(ExportProfile.X);

        Assert.Equal("bt709", _exporter.Probe(output).ColorSpace);
        var raw = Path.Combine(_root, "pixel.raw");
        Run(["-y", "-v", "error", "-i", output, "-frames:v", "1", "-vf", "format=rgb24,crop=1:1", "-pix_fmt", "rgb24", "-f", "rawvideo", raw]);
        var pixel = File.ReadAllBytes(raw);
        Assert.True(pixel[0] > 245 && pixel[1] < 10 && pixel[2] < 10, $"red became {pixel[0]},{pixel[1]},{pixel[2]}");
    }

    [SkippableFact]
    public void Gif_profile_writes_a_gif_with_logo_and_without_sound()
    {
        UseSource("testsrc2=s=1280x720:r=30:d=2", withAudio: true);
        var logo = Make("color=c=red:s=200x100:d=1", "logo.png");
        _store.SaveBrandKit(_project.Id, new BrandKit { Id = "kit", LogoPath = logo });
        _project.BrandKitId = "kit";
        _store.SaveProject(_project);

        var output = Export(ExportProfile.Gif);

        Assert.EndsWith(".gif", output);
        Assert.Equal("GIF89a"u8.ToArray(), File.ReadAllBytes(output)[..6]);
        Assert.Equal((960, 540), (_exporter.Probe(output).Width, _exporter.Probe(output).Height));
    }

    [SkippableFact]
    public void Hundreds_of_cuts_fit_through_the_windows_command_line_limit()
    {
        UseSource("color=c=gray:s=320x180:r=30:d=40", withAudio: true);
        _store.ReplaceProposals(_project.Id, _take.Id, Enumerable.Range(0, 190).Select(i =>
            new EditProposal { TakeId = _take.Id, Kind = EditKind.Cut, Start = i * 0.2 + 0.1, End = i * 0.2 + 0.2 }));
        foreach (var proposal in _store.ListProposals(_project.Id))
        {
            _store.SetProposalStatus(_project.Id, proposal.Id, EditStatus.Accepted);
        }

        var reported = new List<double>();
        var output = Export(ExportProfile.X, progress: new Collect(reported));

        Assert.Equal(21, _exporter.Probe(output).DurationSeconds!.Value, 0.5);
        Assert.InRange(reported[^1], 0.95, 1);
    }

    [SkippableFact]
    public void Canceling_stops_ffmpeg_and_leaves_no_file()
    {
        UseSource("testsrc2=s=1280x720:r=30:d=30");
        using var cancel = new CancellationTokenSource();

        Assert.ThrowsAny<OperationCanceledException>(() => new ExportService(_exporter).Export(
            _store, _project.Id, _take.Id, ExportProfile.YouTube,
            progress: new Collect([], _ => cancel.Cancel()), cancellationToken: cancel.Token));
        Assert.Empty(Directory.EnumerateFiles(_store.ExportsDirectory(_project.Id)));
    }

    [SkippableFact]
    public void Cutting_everything_is_an_error_instead_of_an_uncut_video()
    {
        UseSource("color=c=black:s=320x180:r=30:d=2");
        Accept(EditKind.Cut, 0, 100);

        var error = Assert.Throws<InvalidOperationException>(() => Export());
        Assert.Contains("nothing to export", error.Message);
    }

    [SkippableFact]
    public void An_output_path_with_another_extension_is_refused()
    {
        UseSource("color=c=black:s=320x180:r=30:d=1");
        var document = Path.Combine(_root, "notes.txt");
        File.WriteAllText(document, "keep me");

        Assert.Throws<InvalidOperationException>(() => new ExportService(_exporter).Export(
            _store, _project.Id, _take.Id, ExportProfile.X, document));
        Assert.Equal("keep me", File.ReadAllText(document));
    }

    // ---------------------------------------------------------------- helpers

    private void UseSource(string lavfi, bool withAudio = false)
    {
        Skip.If(ToolLocator.Find("ffmpeg") is null, "ffmpeg is not installed");
        var path = Make(lavfi, "video.mp4", withAudio);
        _take.ApplyVideo("video.mp4", _exporter.Probe(path));
        _store.SaveTake(_project.Id, _take);
    }

    private string Make(string lavfi, string fileName, bool withAudio = false)
    {
        var path = Path.Combine(_store.TakeDirectory(_project.Id, _take.Id), fileName);
        List<string> arguments = ["-y", "-v", "error", "-f", "lavfi", "-i", lavfi];
        if (withAudio)
        {
            arguments.AddRange(["-f", "lavfi", "-i", "sine=frequency=300", "-shortest"]);
        }

        if (fileName.EndsWith(".mp4", StringComparison.Ordinal))
        {
            arguments.AddRange(["-c:v", "libx264", "-preset", "ultrafast", "-crf", "5", "-pix_fmt", "yuv420p"]);
        }
        else
        {
            arguments.AddRange(["-frames:v", "1", "-update", "1"]);
        }

        Run([.. arguments, path]);
        return path;
    }

    private void Accept(EditKind kind, double start, double end, EditRegion? region = null, string? text = null)
    {
        var id = $"edit-{Guid.NewGuid():N}";
        _store.SaveProposal(_project.Id, new EditProposal
        {
            Id = id, TakeId = _take.Id, Kind = kind, Start = start, End = end, Region = region, Text = text,
        });
        _store.SetProposalStatus(_project.Id, id, EditStatus.Accepted);
    }

    private string Export(ExportProfile? profile = null, ExportOptions? options = null, IProgress<double>? progress = null)
    {
        var result = new ExportService(_exporter).Export(
            _store, _project.Id, _take.Id, profile ?? ExportProfile.YouTube, options: options, progress: progress);
        Assert.True(result.Success, result.Error);
        Assert.Empty(result.Warnings);
        return result.OutputPath!;
    }

    private GrayFrame Frame(string video, double time)
    {
        var raw = Path.Combine(_root, $"{Guid.NewGuid():N}.raw");
        Run(["-y", "-v", "error", "-ss", time.ToString(CultureInfo.InvariantCulture), "-i", video,
            "-frames:v", "1", "-pix_fmt", "gray", "-f", "rawvideo", raw]);
        return new GrayFrame(File.ReadAllBytes(raw), _exporter.Probe(video).Width);
    }

    private void Run(IReadOnlyList<string> arguments)
    {
        var result = _runner.Run(ToolLocator.Ffmpeg, arguments);
        Assert.True(result.Success, result.StdErr);
    }

    private sealed record GrayFrame(byte[] Pixels, int Width)
    {
        public double Average() => Pixels.Average(p => (double)p);

        public double Average(int x, int y, int width, int height) => Region(x, y, width, height).Average(p => (double)p);

        /// <summary>Middle and diameter of the one bright disc in the picture.</summary>
        public (double X, double Y, double Size) Disc()
        {
            var bright = Enumerable.Range(0, Pixels.Length).Where(i => Pixels[i] > 128).ToList();
            return bright.Count == 0
                ? default
                : (bright.Average(i => (i % Width) + 0.5), bright.Average(i => (i / Width) + 0.5), 2 * Math.Sqrt(bright.Count / Math.PI));
        }

        public int Brightest(int x, int y, int width, int height) => Region(x, y, width, height).Max();

        public int Contrast(int x, int y, int width, int height)
        {
            var region = Region(x, y, width, height).ToList();
            return region.Max() - region.Min();
        }

        private IEnumerable<byte> Region(int x, int y, int width, int height) =>
            Enumerable.Range(y, height).SelectMany(row => Pixels.Skip(row * Width + x).Take(width));
    }

    /// <summary>Reports on the calling thread; <see cref="Progress{T}"/> would report whenever it likes.</summary>
    private sealed class Collect(List<double> values, Action<double>? then = null) : IProgress<double>
    {
        public void Report(double value)
        {
            values.Add(value);
            then?.Invoke(value);
        }
    }
}
