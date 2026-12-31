using Clapper.Core.Recording;
using Xunit;

namespace Clapper.Core.Tests;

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
    public void Window_recording_targets_one_window()
    {
        var args = RecordingCommandBuilder.BuildRecordArguments(
            new RecordingSpec { Platform = CapturePlatform.Windows, WindowTitle = "Program.cs — Visual Studio Code" }, "chunk_%03d.mp4", null);

        Assert.Contains("title=Program.cs — Visual Studio Code", args);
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

        // Main output maps screen video (input 0) + mic audio (input 1); camera output maps input 2.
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

        // ddagrab reads whole monitors, so a single window falls back to gdigrab.
        var window = string.Join(' ', RecordingCommandBuilder.BuildRecordArguments(spec with { WindowTitle = "Editor" }, "chunk_%03d.mp4", null));
        Assert.Contains("gdigrab", window);
        Assert.Contains("libx264", window);
    }
}
