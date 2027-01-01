using PatBaumgartner.Clapper.Core.Recording;
using PatBaumgartner.Clapper.Core.Runtime;
using Xunit;

namespace PatBaumgartner.Clapper.Core.Tests;

public class RecordingCommandBuilderTests
{
    private static string ArgAfter(IReadOnlyList<string> args, string flag) =>
        args[args.ToList().IndexOf(flag) + 1];

    [Fact]
    public void Screen_only_recording_captures_the_desktop_chunked()
    {
        var args = RecordingCommandBuilder.BuildRecordArguments(
            new RecordingSpec { Platform = CapturePlatform.Windows, MaxDurationSeconds = null }, "C:\\takes\\chunk_%03d.mp4", cameraOutputPath: null);

        Assert.Equal("-y", args[0]);
        Assert.Contains("gdigrab", args);
        Assert.Equal("desktop", ArgAfter(args, "-i")); // first -i is the screen
        Assert.Contains("-f", args);
        Assert.Contains("segment", args);
        Assert.Equal("C:\\takes\\chunk_%03d.mp4", args[^1]);
        Assert.Contains("-an", args); // no mic: the output stays video-only
        Assert.DoesNotContain("-t", args); // no duration limit

        // The GOP is pinned to 2s so chunk boundaries land on keyframes (the segment muxer can
        // only split there) and the final video keeps a seek-friendly keyframe every 2s.
        Assert.Equal("60", ArgAfter(args, "-g"));
    }

    [Fact]
    public void The_sound_of_a_mono_microphone_does_not_hang_the_encoder()
    {
        // At 192k, ffmpeg 9 never finishes this: a short beep after silence in one channel.
        var args = RecordingCommandBuilder.BuildRecordArguments(
            new RecordingSpec { Platform = CapturePlatform.Windows, RecordMic = true, MicDevice = "mic" }, "chunk_%03d.mp4", null);

        var result = new ProcessRunner().Run(
            ToolLocator.Ffmpeg,
            ["-v", "error", "-f", "lavfi", "-i", "aevalsrc='if(between(t,1,1.1),0.5*sin(2*PI*880*t),0)':s=48000:d=3:c=mono",
                "-c:a", ArgAfter(args, "-c:a"), "-b:a", ArgAfter(args, "-b:a"), "-f", "null", "-"],
            timeout: TimeSpan.FromSeconds(20));

        Assert.True(result.Success, result.StdErr);
    }

    [Fact]
    public void Test_pattern_is_paced_to_real_time()
    {
        // Without -re, testsrc2 generates content at encoding speed — hundreds of times real
        // time — which would make chunk boundaries meaningless. Verified empirically.
        var args = RecordingCommandBuilder.BuildRecordArguments(
            new RecordingSpec { Platform = CapturePlatform.Windows, TestPattern = true }, "chunk_%03d.mp4", null);

        Assert.Contains("-re", args);
        var reIndex = args.ToList().IndexOf("-re");
        var inputIndex = args.ToList().IndexOf("-i");
        Assert.True(reIndex < inputIndex, "-re must precede the input it paces");
    }

    [Fact]
    public void A_window_is_recorded_by_its_place_on_the_screen()
    {
        var spec = new RecordingSpec
        {
            Platform = CapturePlatform.Windows,
            Region = new CaptureRegion(2020, 50, 1280, 720),
            GpuOutput = 1,
            GpuPart = new CaptureRegion(100, 50, 1280, 720),
        };

        Assert.Contains("ddagrab=output_idx=1:framerate=30:offset_x=100:offset_y=50:video_size=1280x720",
            RecordingCommandBuilder.BuildRecordArguments(spec with { Method = CaptureMethod.GpuEncoded }, "chunk_%03d.mp4", null));
        Assert.Contains("-offset_x 2020 -offset_y 50 -video_size 1280x720 -i desktop",
            string.Join(' ', RecordingCommandBuilder.BuildRecordArguments(spec, "chunk_%03d.mp4", null)));
    }

    [Theory]
    [InlineData("PowerPoint", 3)] // the slideshow starts with it, the editor only contains it
    [InlineData("scrum.pptx - PowerPoint", 2)]
    [InlineData("wbe – einführung", 4)]
    [InlineData("WBE – Einführung - Microsoft Edge", 4)] // the title has an invisible character
    [InlineData("record", 1)] // only the terminal matches, so it is meant
    [InlineData("Excel", null)]
    public void A_window_is_found_by_what_people_type(string wanted, int? expected)
    {
        OpenWindow[] windows =
        [
            new(1, "clapper record demo --window PowerPoint"),
            new(2, "scrum.pptx - PowerPoint"),
            new(3, "PowerPoint Slide Show - scrum.pptx"),
            new(4, "WBE – Einführung - Microsoft\u200b Edge"),
        ];

        Assert.Equal(expected, (int?)WindowFinder.Match(windows, wanted)?.Handle);
    }

    [Fact]
    public void Of_a_window_the_part_on_its_monitor_is_recorded_with_even_sides()
    {
        CaptureRegion[] monitors = [new(0, 0, 1920, 1080), new(1920, 0, 2560, 1440)];

        Assert.Equal(new CaptureRegion(100, 100, 800, 600), WindowFinder.Visible(new CaptureRegion(100, 100, 801, 601), monitors));
        Assert.Equal(new CaptureRegion(1920, 0, 1000, 700), WindowFinder.Visible(new CaptureRegion(1900, -20, 1020, 720), monitors));
        Assert.Null(WindowFinder.Visible(new CaptureRegion(-5000, 0, 800, 600), monitors));
    }

    [Fact]
    public void Mic_and_camera_add_dshow_inputs_and_a_second_output()
    {
        var args = RecordingCommandBuilder.BuildRecordArguments(
            new RecordingSpec
            {
                Platform = CapturePlatform.Windows,
                RecordMic = true,
                MicDevice = "Microphone Array (Intel)",
                RecordCamera = true,
                CameraDevice = "OV01A",
                MaxDurationSeconds = 60,
            },
            "chunk_%03d.mp4",
            "camera.mp4");

        Assert.Contains("audio=Microphone Array (Intel)", args);
        Assert.Contains("video=OV01A", args);
        Assert.Contains("60", args); // -t 60 on both outputs
        Assert.Equal("camera.mp4", args[^1]);

        // The screen is opened last, because a microphone needs up to two seconds to start.
        Assert.True(args.ToList().IndexOf("gdigrab") > args.ToList().LastIndexOf("dshow"));
        Assert.Equal("2:v", ArgAfter(args, "-map"));
        Assert.Contains("0:v", args);
        Assert.Contains("1:a", args);
        Assert.Contains("2:v", args);
        Assert.Contains("-c:a", args); // mic audio is encoded
    }

    [Fact]
    public void Test_pattern_replaces_screen_and_mic_with_lavfi_sources()
    {
        var args = RecordingCommandBuilder.BuildRecordArguments(
            new RecordingSpec { Platform = CapturePlatform.Windows, TestPattern = true, RecordMic = true, Width = 640, Height = 360 },
            "chunk_%03d.mp4", null);

        Assert.Contains("testsrc2=size=640x360:rate=30", args);
        Assert.Contains("sine=frequency=440:sample_rate=44100", args);
        Assert.DoesNotContain("gdigrab", args);
        Assert.DoesNotContain("dshow", args);
    }

    [Theory]
    [InlineData(CaptureMethod.Gdi)]
    [InlineData(CaptureMethod.Gpu)]
    [InlineData(CaptureMethod.GpuEncoded)]
    public void System_sound_on_Windows_only_asks_ffmpeg_when_the_picture_started(CaptureMethod method)
    {
        var spec = new RecordingSpec { Platform = CapturePlatform.Windows, Method = method };
        var plain = RecordingCommandBuilder.BuildRecordArguments(spec, "chunk_%03d.mp4", null).ToList();
        var withSound = RecordingCommandBuilder.BuildRecordArguments(spec with { RecordSystemSound = true }, "chunk_%03d.mp4", null).ToList();

        var filter = plain.IndexOf("-vf") + 1;
        Assert.Equal("select='if(lt(t,4),print(time(0)-t),1)'," + plain[filter], withSound[filter]);
        withSound[filter] = plain[filter];
        Assert.Equal(plain, withSound);
    }

    [Fact]
    public void System_sound_on_Linux_is_one_more_input_mixed_with_the_microphone()
    {
        var spec = new RecordingSpec { Platform = CapturePlatform.LinuxX11, RecordSystemSound = true };
        var alone = RecordingCommandBuilder.BuildRecordArguments(spec, "chunk_%03d.mp4", null);
        Assert.Contains("@DEFAULT_MONITOR@", alone);
        Assert.Contains("0:a", alone);
        Assert.DoesNotContain("-filter_complex", alone);

        var mixed = RecordingCommandBuilder.BuildRecordArguments(spec with { RecordMic = true, MicDevice = "default" }, "chunk_%03d.mp4", null);
        Assert.Contains("[0:a]", ArgAfter(mixed, "-filter_complex"));
        Assert.Contains("[1:a]", ArgAfter(mixed, "-filter_complex"));
        Assert.Contains("normalize=0", ArgAfter(mixed, "-filter_complex"));
        Assert.Contains("[sound]", mixed);
        Assert.DoesNotContain("-af", mixed);
    }

    [Fact]
    public void System_sound_elsewhere_is_a_clear_error()
    {
        var error = Assert.Throws<InvalidOperationException>(() => RecordingCommandBuilder.BuildRecordArguments(
            new RecordingSpec { Platform = CapturePlatform.Unsupported, TestPattern = true, RecordSystemSound = true }, "chunk_%03d.mp4", null));
        Assert.Contains("only be recorded on Windows and Linux", error.Message);
    }

    [Theory]
    [InlineData("1767225600.500000", true)]
    [InlineData("[Eval @ 0000000a225fef20] 1767225600.500000", true)]
    [InlineData("frame=   30 fps= 30 q=-1.0 size=N/A time=00:00:01.00 bitrate=N/A speed=1x", false)]
    [InlineData("  Duration: N/A, start: 1767225600.500000, bitrate: N/A", false)]
    public void The_start_of_the_picture_is_read_from_ffmpeg_old_and_new(string line, bool isReport) =>
        Assert.Equal(isReport ? DateTimeOffset.UnixEpoch.AddSeconds(1767225600.5) : null, RecordingCommandBuilder.ParsePictureStart(line));

    [Fact]
    public void Duration_limit_is_applied_to_every_output()
    {
        var args = RecordingCommandBuilder.BuildRecordArguments(
            new RecordingSpec { Platform = CapturePlatform.Windows, TestPattern = true, RecordCamera = true, CameraDevice = "cam", MaxDurationSeconds = 5 },
            "chunk_%03d.mp4", "camera.mp4");

        Assert.Equal(2, args.Count(a => a == "-t")); // main output and camera output
    }

    [Fact]
    public void Recording_without_a_video_source_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => RecordingCommandBuilder.BuildRecordArguments(
            new RecordingSpec { Platform = CapturePlatform.Windows, RecordScreen = false }, "chunk_%03d.mp4", null));
    }

    [Fact]
    public void Camera_recording_without_an_output_path_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => RecordingCommandBuilder.BuildRecordArguments(
            new RecordingSpec { Platform = CapturePlatform.Windows, RecordCamera = true, CameraDevice = "cam" }, "chunk_%03d.mp4", null));
    }

    [Fact]
    public void Device_list_is_parsed_from_ffmpeg_stderr()
    {
        var stderr = """
            [dshow @ 000001bc9e422200] "Microsoft Basic Render Driver" (video)
            [dshow @ 000001bc9e422200]   Alternative name "@device_pnp_\\?\display#int3480#4&255e004d&7&uid144512#{65e8773d-8f56-11d0-a3b9-00a0c9223196}\{fb8a467a-9c2e-4b71-aace-e65cb1fa0ee3}"
            [dshow @ 000001bc9e422200] "OV01A" (video)
            [dshow @ 000001bc9e422200] "Microphone Array (Intel® Smart Sound Technology for MIPI SoundWire® Audio)" (audio)
            [dshow @ 000001bc9e422200] Error opening input file dummy.
            """;

        var devices = RecordingCommandBuilder.ParseDeviceList(stderr);

        Assert.Equal(3, devices.Count); // "Alternative name" lines are not devices
        Assert.Equal("OV01A", devices[1].Name);
        Assert.True(devices[1].IsVideo);
        Assert.Contains("Microphone Array", devices[2].Name);
        Assert.False(devices[2].IsVideo);
        Assert.DoesNotContain(devices, d => d.Name.StartsWith("Alternative", StringComparison.Ordinal));
    }

    [Fact]
    public void Concat_list_quotes_paths_and_escapes_embedded_quotes()
    {
        var content = RecordingCommandBuilder.BuildConcatListContent(
            ["C:\\takes\\chunk_000.mp4", "C:\\it's\\chunk_001.mp4"]);

        Assert.Equal("file 'C:\\takes\\chunk_000.mp4'\nfile 'C:\\it'\\''s\\chunk_001.mp4'\n", content);
    }

    [Fact]
    public void Concat_arguments_stream_copy_without_re_encoding()
    {
        var args = RecordingCommandBuilder.BuildConcatArguments("list.txt", "video.mp4");

        Assert.Equal(["-y", "-f", "concat", "-safe", "0", "-i", "list.txt", "-c", "copy", "video.mp4"], args);
    }

    [Fact]
    public void One_monitor_is_captured_by_its_position_and_size()
    {
        var args = RecordingCommandBuilder.BuildRecordArguments(
            new RecordingSpec { Platform = CapturePlatform.Windows, Region = new CaptureRegion(-1920, 40, 1920, 1080) }, "chunk_%03d.mp4", null);

        Assert.Contains("-offset_x -1920 -offset_y 40 -video_size 1920x1080 -i desktop", string.Join(' ', args));
    }

    [Fact]
    public void Linux_records_x11_pulse_and_v4l2()
    {
        var args = string.Join(' ', RecordingCommandBuilder.BuildRecordArguments(
            new RecordingSpec
            {
                Platform = CapturePlatform.LinuxX11,
                Region = new CaptureRegion(10, 20, 800, 600),
                RecordMic = true, MicDevice = "default",
                RecordCamera = true, CameraDevice = "/dev/video0",
            }, "chunk_%03d.mp4", "camera_%03d.mp4"));

        Assert.Contains("-f x11grab -framerate 30 -video_size 800x600", args);
        Assert.Contains("+10,20", args);
        Assert.Contains("-f pulse -i default", args);
        Assert.Contains("-f v4l2", args);
        Assert.EndsWith("camera_%03d.mp4", args);
    }

    [Fact]
    public void A_system_without_screen_capture_says_what_to_do_instead()
    {
        var error = Assert.Throws<InvalidOperationException>(() => RecordingCommandBuilder.BuildRecordArguments(
            new RecordingSpec { Platform = CapturePlatform.Unsupported }, "chunk_%03d.mp4", null));

        Assert.Contains("clapper add", error.Message);
    }

    [Fact]
    public void The_graphics_card_records_and_encodes_when_it_can()
    {
        var spec = new RecordingSpec { Platform = CapturePlatform.Windows, Method = CaptureMethod.GpuEncoded, GpuOutput = 1 };
        var args = string.Join(' ', RecordingCommandBuilder.BuildRecordArguments(spec, "chunk_%03d.mp4", null));

        Assert.Contains("ddagrab=output_idx=1:framerate=30", args);
        Assert.Contains("h264_mf -hw_encoding 1", args);
        Assert.Contains("-g 60", args); // chunks can only start at a keyframe
    }
}
