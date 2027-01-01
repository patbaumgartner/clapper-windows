using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;
using PatBaumgartner.Clapper.Core.Export;
using PatBaumgartner.Clapper.Core.Runtime;
using PatBaumgartner.Clapper.Core.Storage;
using Xunit;

namespace PatBaumgartner.Clapper.Core.Tests;

/// <summary>Joins real takes with the real ffmpeg. Whether picture and sound still meet after a join shows only in the file.</summary>
public sealed class JoinedExportTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("clapper join's, [a] test ").FullName;
    private readonly ProcessRunner _runner = new();
    private readonly ProjectStore _store;
    private readonly FfmpegExporter _exporter;
    private readonly Project _project;

    public JoinedExportTests()
    {
        _store = new ProjectStore(_root);
        _exporter = new FfmpegExporter(_runner);
        _project = _store.CreateProject("Join");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [SkippableFact]
    public void Takes_of_any_shape_become_one_video_with_picture_and_sound_in_step()
    {
        // Each take with sound flashes and beeps one second in.
        var first = AddTake("First", "640x480", 30, 3.4, "44100:c=stereo");
        AddTake("Silent", "320x240", 15, 31 / 15.0);
        var third = AddTake("Third", "1280x720", 25, 4.72, "22050:c=mono");
        Accept(third, EditKind.Cut, 2, 3);
        var reported = new List<double>();

        var result = Join(ExportProfile.X, progress: new Collect(reported));

        // 102 + 62 + 112 frames.
        const double expected = 276 / 30.0;
        Assert.Equal(expected, result.OutputDurationSeconds, 0.001);
        Assert.Equal(reported.Order(), reported);
        Assert.InRange(reported[^1], 0.96, 1);

        using var probe = JsonDocument.Parse(Probe(result.OutputPath!));
        var streams = probe.RootElement.GetProperty("streams").EnumerateArray().ToList();
        var video = streams.Single(s => s.GetProperty("codec_type").GetString() == "video");
        var audio = streams.Single(s => s.GetProperty("codec_type").GetString() == "audio");
        Assert.Equal((1280, 720), (video.GetProperty("width").GetInt32(), video.GetProperty("height").GetInt32()));
        Assert.Equal("276", video.GetProperty("nb_frames").GetString());
        Assert.Equal(expected, Number(video, "duration"), 0.001);
        Assert.Equal(expected, Number(audio, "duration"), 0.03);

        var chapters = probe.RootElement.GetProperty("chapters").EnumerateArray()
            .Select(c => (Number(c, "start_time"), c.GetProperty("tags").GetProperty("title").GetString())).ToList();
        Assert.Equal([(0, "First"), (3.4, "Silent"), (5.467, "Third")], chapters);

        double[] flashes = [1, 6.467];
        AssertTimes(flashes, Flashes(result.OutputPath!), 0.02);
        AssertTimes(flashes, Beeps(result.OutputPath!), 0.02);

        Assert.All(_store.ListTakes(_project.Id), t => Assert.Equal(TakeStatus.Exported, t.Status));
        Assert.Equal(first, _store.ListTakes(_project.Id)[0].Id);
        AssertOnlyFinishedFiles(1);
    }

    [SkippableFact]
    public void Each_take_keeps_its_own_camera()
    {
        AddTake("Without", "640x360", 30, 1);
        var second = _store.LoadTake(_project.Id, AddTake("With", "640x360", 30, 2))!;
        Run(["-y", "-v", "error", "-f", "lavfi", "-i", "color=c=white:s=320x240:r=30:d=2", "-pix_fmt", "yuv420p",
            Path.Combine(_store.TakeDirectory(_project.Id, second.Id), "camera.mp4")]);
        second.CameraFile = "camera.mp4";
        _store.SaveTake(_project.Id, second);
        _store.Apply(_project.Id, CameraMoves.Place([], second.Id, 2, 1, CameraLook.Full, null));

        var output = Join(ExportProfile.X).OutputPath!;

        Assert.True(Brightness(output, 0.5) < 135);
        Assert.InRange(Brightness(output, 1.5), 129, 160); // the circle in the corner
        Assert.True(Brightness(output, 2.7) > 250);        // the whole frame
    }

    private double Brightness(string video, double time)
    {
        var raw = Path.Combine(_root, "frame.raw");
        Run(["-y", "-v", "error", "-ss", time.ToString(CultureInfo.InvariantCulture), "-i", video, "-frames:v", "1", "-pix_fmt", "gray", "-f", "rawvideo", raw]);
        return File.ReadAllBytes(raw).Average(p => (double)p);
    }

    [SkippableFact]
    public void Chosen_takes_appear_in_the_given_order_with_their_captions()
    {
        var first = AddTake("First", "320x180", 30, 2, "48000:c=mono");
        AddTake("Left out", "320x180", 30, 2);
        var third = AddTake("Third", "320x180", 30, 3);
        Say(first, 0.5, 1.5, "one");
        Say(third, 1, 2, "three");

        var result = Join(ExportProfile.X, [third, first], new ExportOptions { Captions = CaptionMode.Srt });

        Assert.Equal(5, result.OutputDurationSeconds, 0.001);
        var captions = File.ReadAllText(Path.ChangeExtension(result.OutputPath!, ".srt"));
        Assert.Equal("1\n00:00:01,000 --> 00:00:02,000\nthree\n\n2\n00:00:03,500 --> 00:00:04,500\none\n\n", captions);
        AssertTimes([4], Beeps(result.OutputPath!), 0.02);
    }

    [SkippableFact]
    public void A_beep_in_a_mono_take_does_not_hang_the_encoder()
    {
        // ffmpeg 9 never finishes this sound as mono AAC at 192k.
        var take = AddTake("Beep", "320x180", 30, 4, "48000:c=mono");
        using var giveUp = new CancellationTokenSource(TimeSpan.FromMinutes(1));

        Assert.True(new ExportService(_exporter).Export(_store, _project.Id, take, ExportProfile.X, cancellationToken: giveUp.Token).Success);
    }

    [SkippableFact]
    public void Burned_captions_show_at_the_right_time_after_a_join()
    {
        AddTake("First", "1280x720", 30, 2);
        Say(AddTake("Second", "1280x720", 30, 3), 1.5, 2.5, "Hello");

        var result = Join(ExportProfile.X, options: new ExportOptions { Captions = CaptionMode.Burn }, warnings: 1);

        Assert.InRange(Brightest(result.OutputPath!, 3.3), 0, 180);
        Assert.InRange(Brightest(result.OutputPath!, 4), 220, 255);
    }

    [SkippableFact]
    public void A_gif_can_be_joined_too()
    {
        AddTake("First", "640x360", 30, 2, "48000:c=mono");
        AddTake("Second", "320x240", 25, 1.5);

        var result = Join(ExportProfile.Gif);

        Assert.Equal("GIF89a"u8.ToArray(), File.ReadAllBytes(result.OutputPath!)[..6]);
        Assert.Equal(3.5, _exporter.Probe(result.OutputPath!).DurationSeconds!.Value, 0.1);
        AssertOnlyFinishedFiles(1);
    }

    [SkippableFact]
    public void A_take_with_nothing_left_is_left_out_and_said_so()
    {
        AddTake("Keep", "320x180", 30, 1);
        Accept(AddTake("Gone", "320x180", 30, 1), EditKind.Cut, 0, 10);
        _store.CreateTake(_project.Id, "Never recorded");

        var result = Join(ExportProfile.X, warnings: 2);

        Assert.Equal(1, result.OutputDurationSeconds, 0.001);
        Assert.Contains("'Gone' is left out", result.Warnings[0]);
        Assert.Contains("'Never recorded' has no video", result.Warnings[1]);
    }

    [SkippableFact]
    public void Nothing_left_in_any_take_is_an_error()
    {
        Accept(AddTake("Gone", "320x180", 30, 1), EditKind.Cut, 0, 10);

        Assert.Throws<InvalidOperationException>(() => Join(ExportProfile.X));
    }

    [SkippableTheory]
    [InlineData(0.3)]  // the first take
    [InlineData(0.6)]  // the second
    [InlineData(0.96)] // joining them
    public void Canceling_at_any_point_leaves_no_file(double share)
    {
        AddTake("First", "320x180", 30, 4, "48000:c=mono");
        AddTake("Second", "320x180", 30, 4, "48000:c=mono");
        using var cancel = new CancellationTokenSource();

        Assert.ThrowsAny<OperationCanceledException>(() => new ExportService(_exporter).ExportJoined(
            _store, _project.Id, null, ExportProfile.X,
            progress: new Collect([], value =>
            {
                if (value >= share)
                {
                    cancel.Cancel();
                }
            }),
            cancellationToken: cancel.Token));

        AssertOnlyFinishedFiles(0);
        Assert.All(_store.ListTakes(_project.Id), t => Assert.NotEqual(TakeStatus.Exported, t.Status));
    }

    [SkippableFact]
    public void Exports_in_the_same_second_keep_their_own_files_and_recordings_are_safe()
    {
        var take = AddTake("Only", "320x180", 30, 1);

        var files = Enumerable.Range(0, 3).Select(_ => Join(ExportProfile.X).OutputPath).ToList();
        files.Add(new ExportService(_exporter).Export(_store, _project.Id, take, ExportProfile.X).OutputPath);

        Assert.Equal(4, files.Distinct().Count());
        AssertOnlyFinishedFiles(4);

        var recording = Path.Combine(_store.TakeDirectory(_project.Id, take), "video.mp4");
        var before = new FileInfo(recording).Length;
        Assert.Throws<InvalidOperationException>(() => new ExportService(_exporter).ExportJoined(_store, _project.Id, null, ExportProfile.X, recording));
        Assert.Equal(before, new FileInfo(recording).Length);
    }

    [SkippableFact]
    public void A_take_listed_twice_or_unknown_is_refused()
    {
        var take = AddTake("Only", "320x180", 30, 1);

        Assert.Contains("listed twice", Assert.Throws<InvalidOperationException>(() => Join(ExportProfile.X, [take, take])).Message);
        Assert.Contains("not found", Assert.Throws<InvalidOperationException>(() => Join(ExportProfile.X, ["take-nope"])).Message);
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>A gray take that turns white for 0.2 s after one second, with a beep when <paramref name="sound"/> names a format.</summary>
    private string AddTake(string title, string size, int framerate, double duration, string? sound = null)
    {
        Skip.If(ToolLocator.Find("ffmpeg") is null, "ffmpeg is not installed");
        var take = _store.CreateTake(_project.Id, title);
        var path = Path.Combine(_store.TakeDirectory(_project.Id, take.Id), "video.mp4");
        var length = duration.ToString(CultureInfo.InvariantCulture);
        var flash = sound is null ? string.Empty : ",drawbox=color=white:t=fill:enable='between(t,0.99,1.19)'";
        List<string> arguments = ["-y", "-v", "error", "-f", "lavfi", "-i", $"color=c=gray:s={size}:r={framerate}:d={length}{flash}"];
        if (sound is not null)
        {
            arguments.AddRange(["-f", "lavfi", "-i", $"aevalsrc='if(between(t,1,1.2),0.5*sin(2*PI*1000*t),0)':s={sound}:d={length}"]);
        }

        arguments.AddRange(["-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", path]);
        Run(arguments);
        take.ApplyVideo("video.mp4", _exporter.Probe(path));
        _store.SaveTake(_project.Id, take);
        return take.Id;
    }

    private void Accept(string takeId, EditKind kind, double start, double end)
    {
        var id = $"edit-{Guid.NewGuid():N}";
        _store.SaveProposal(_project.Id, new EditProposal { Id = id, TakeId = takeId, Kind = kind, Start = start, End = end });
        _store.SetProposalStatus(_project.Id, id, EditStatus.Accepted);
    }

    private void Say(string takeId, double start, double end, string text) =>
        _store.SaveTranscript(_project.Id, takeId, new Transcript { Words = [new TranscriptWord { Start = start, End = end, Text = text }] });

    private ExportResult Join(
        ExportProfile profile, IReadOnlyList<string>? takes = null, ExportOptions? options = null, IProgress<double>? progress = null, int warnings = 0)
    {
        var result = new ExportService(_exporter).ExportJoined(_store, _project.Id, takes, profile, options: options, progress: progress);
        Assert.True(result.Success, result.Error);
        Assert.Equal(warnings, result.Warnings.Count);
        return result;
    }

    private void AssertOnlyFinishedFiles(int count)
    {
        var folder = _store.ExportsDirectory(_project.Id);
        Assert.Equal(count, Directory.EnumerateFileSystemEntries(folder).Count());
    }

    private static void AssertTimes(double[] expected, List<double> actual, double tolerance)
    {
        Assert.Equal(expected.Length, actual.Count);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], actual[i], tolerance);
        }
    }

    /// <summary>When the picture turns white.</summary>
    private List<double> Flashes(string video)
    {
        var log = Run(["-i", video, "-an", "-vf", "negate,blackdetect=d=0.05:pix_th=0.2:pic_th=0.5", "-f", "null", "-"]);
        return Times(log, @"black_start:([\d.]+)");
    }

    /// <summary>When silence ends; the end of the file counts as one and is left out.</summary>
    private List<double> Beeps(string video)
    {
        var length = _exporter.Probe(video).DurationSeconds!.Value;
        var log = Run(["-i", video, "-vn", "-af", "silencedetect=n=-40dB:d=0.15", "-f", "null", "-"]);
        return Times(log, @"silence_end: ([\d.]+)").Where(t => t < length - 0.1).ToList();
    }

    private static List<double> Times(string log, string pattern) =>
        Regex.Matches(log, pattern).Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();

    private int Brightest(string video, double time)
    {
        var raw = Path.Combine(_root, "frame.raw");
        Run(["-y", "-v", "error", "-ss", time.ToString(CultureInfo.InvariantCulture), "-i", video, "-frames:v", "1", "-pix_fmt", "gray", "-f", "rawvideo", raw]);
        return File.ReadAllBytes(raw).Max();
    }

    private string Probe(string video)
    {
        var result = _runner.Run(ToolLocator.Ffprobe, ["-v", "error", "-print_format", "json", "-show_streams", "-show_chapters", video]);
        Assert.True(result.Success, result.StdErr);
        return result.StdOut;
    }

    private static double Number(JsonElement element, string name) =>
        double.Parse(element.GetProperty(name).GetString()!, CultureInfo.InvariantCulture);

    private string Run(IReadOnlyList<string> arguments)
    {
        var result = _runner.Run(ToolLocator.Ffmpeg, arguments);
        Assert.True(result.Success, result.StdErr);
        return result.StdErr;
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
