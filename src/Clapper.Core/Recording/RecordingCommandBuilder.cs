using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PatBaumgartner.Clapper.Core.Recording;

/// <summary>
/// Builds the ffmpeg argument lists for recording. Pure functions of their inputs, so the whole
/// recording surface is testable without a camera, a microphone or a desktop:
/// <list type="bullet">
/// <item>screen via ddagrab or gdigrab on Windows, x11grab on Linux, or a synthetic test pattern;</item>
/// <item>microphone and camera via DirectShow, or PulseAudio and V4L2 on Linux;</item>
/// <item>system sound via PulseAudio on Linux; on Windows <see cref="SystemSoundRecorder"/> records it and it is mixed in at the end;</item>
/// <item>crash-safe chunked MP4 output (the segment muxer) that a later concat pass finalizes;</item>
/// <item>device enumeration parsing for <c>ffmpeg -list_devices</c>.</item>
/// </list>
/// </summary>
public static partial class RecordingCommandBuilder
{
    /// <summary>
    /// Builds the recording command. The main output is the take video (screen + mic) written as
    /// chunked MP4s matching <paramref name="segmentPattern"/>; when a camera is recorded, a second
    /// output writes the camera stream to <paramref name="cameraOutputPath"/> as its own file.
    /// </summary>
    /// <param name="spec">What to record.</param>
    /// <param name="segmentPattern">Main output pattern, e.g. <c>C:\takes\chunk_%03d.mp4</c>.</param>
    /// <param name="cameraOutputPath">Camera output pattern, e.g. <c>C:\takes\camera_%03d.mp4</c>; null when no camera is recorded.</param>
    public static IReadOnlyList<string> BuildRecordArguments(RecordingSpec spec, string segmentPattern, string? cameraOutputPath)
    {
        if (!spec.RecordScreen && !spec.TestPattern)
        {
            throw new ArgumentException("A recording needs a screen or a test pattern as its video source.", nameof(spec));
        }

        if (spec is { WindowTitle: not null, Platform: CapturePlatform.Windows, TestPattern: false })
        {
            throw new ArgumentException("The window has to be looked up first, see WindowFinder.", nameof(spec));
        }

        if (spec.RecordCamera && cameraOutputPath is null)
        {
            throw new ArgumentException("Recording a camera needs an output path for the camera file.", nameof(spec));
        }

        if (spec.Platform == CapturePlatform.Unsupported && (!spec.TestPattern || spec.RecordCamera))
        {
            throw new InvalidOperationException(
                "Clapper records on Windows and on Linux with X11. Here, record with another tool and import the file with: clapper add <projectId> <video>");
        }

        if (spec.Platform == CapturePlatform.Unsupported && spec.RecordSystemSound)
        {
            throw new InvalidOperationException("The sound of this computer can only be recorded on Windows and Linux. Record without it.");
        }

        var arguments = new List<string> { "-y", "-hide_banner" };
        var nextInput = 0;

        // Every input starts at zero in the video, whenever it began. Opening a microphone takes up to
        // two seconds, so the screen comes last: the other way round the voice was that much too early.
        var cameraInput = -1;
        if (spec.RecordCamera)
        {
            AddCameraInput(arguments, spec);
            cameraInput = nextInput++;
        }

        var audioInput = -1;
        if (spec.RecordMic)
        {
            AddMicInput(arguments, spec);
            audioInput = nextInput++;
        }

        var systemSoundInput = -1;
        if (spec is { RecordSystemSound: true, Platform: CapturePlatform.LinuxX11 })
        {
            arguments.AddRange(SystemSoundInput);
            systemSoundInput = nextInput++;
        }

        var screenInput = nextInput;
        AddVideoInput(arguments, spec);

        // --- main output: the take, chunked for crash safety --------------
        arguments.AddRange(["-map", $"{Int(screenInput)}:v"]);
        if (audioInput >= 0 && systemSoundInput >= 0)
        {
            arguments.AddRange(["-filter_complex", MixFilter($"{Int(audioInput)}:a", $"{Int(systemSoundInput)}:a", KeepInStep), "-map", "[sound]"]);
        }
        else if (Math.Max(audioInput, systemSoundInput) is >= 0 and var onlyInput)
        {
            arguments.AddRange(["-map", $"{Int(onlyInput)}:a", "-af", KeepInStep]);
        }

        AddScreenEncoder(arguments, spec, reportStart: spec is { RecordSystemSound: true, Platform: CapturePlatform.Windows });

        if (audioInput >= 0 || systemSoundInput >= 0)
        {
            // Not 192k: a microphone may have one channel, and there ffmpeg 9 can hang in the middle of
            // the recording, see FfmpegCommandBuilder.SoundCodec.
            arguments.AddRange(["-c:a", "aac", "-b:a", "160k"]);
        }
        else
        {
            arguments.Add("-an");
        }

        AddChunkedOutput(arguments, spec, segmentPattern);

        // --- camera output: its own file, chunked the same way --------------
        if (spec.RecordCamera)
        {
            arguments.AddRange(["-map", $"{Int(cameraInput)}:v"]);
            AddVideoEncoder(arguments, spec);
            arguments.Add("-an");
            AddChunkedOutput(arguments, spec, cameraOutputPath!);
        }

        return arguments;
    }

    private static void AddVideoInput(List<string> arguments, RecordingSpec spec)
    {
        if (spec.TestPattern)
        {
            // -re paces the synthetic source to real time, exactly like a screen or camera does.
            // Without it, testsrc2 generates content at encoding speed (hundreds of times real
            // time), which would make chunk boundaries and durations meaningless.
            arguments.AddRange(["-re", "-f", "lavfi", "-i", $"testsrc2=size={Size(spec.Width, spec.Height)}:rate={Fmt(spec.Framerate)}"]);
            return;
        }

        if (spec.Platform == CapturePlatform.LinuxX11)
        {
            if (spec.WindowTitle is not null)
            {
                throw new InvalidOperationException("Recording a single window works on Windows only. Leave out --window to record the screen.");
            }

            var display = Environment.GetEnvironmentVariable("DISPLAY") is { Length: > 0 } value ? value : ":0";
            arguments.AddRange(["-f", "x11grab", "-framerate", Fmt(spec.Framerate)]);
            if (spec.Region is { } area)
            {
                arguments.AddRange(["-video_size", Size(area.Width, area.Height)]);
                display += $"+{Int(area.X)},{Int(area.Y)}";
            }

            arguments.AddRange(["-i", display]);
            return;
        }

        if (spec.Method != CaptureMethod.Gdi)
        {
            var part = spec.GpuPart is { } p
                ? $":offset_x={Int(p.X)}:offset_y={Int(p.Y)}:video_size={Size(p.Width, p.Height)}"
                : string.Empty;
            arguments.AddRange(["-f", "lavfi", "-i", $"ddagrab=output_idx={Int(spec.GpuOutput)}:framerate={Fmt(spec.Framerate)}{part}"]);
            return;
        }

        arguments.AddRange(["-f", "gdigrab", "-framerate", Fmt(spec.Framerate)]);
        if (spec.Region is { } region)
        {
            arguments.AddRange(["-offset_x", Int(region.X), "-offset_y", Int(region.Y), "-video_size", Size(region.Width, region.Height)]);
        }

        arguments.AddRange(["-i", "desktop"]);
    }

    private static void AddMicInput(List<string> arguments, RecordingSpec spec)
    {
        if (spec.TestPattern)
        {
            // A tone stands in for the microphone: the audio pipeline is exercised, no room noise is recorded.
            arguments.AddRange(["-f", "lavfi", "-i", "sine=frequency=440:sample_rate=44100"]);
            return;
        }

        var device = spec.MicDevice ?? throw new ArgumentException(
            "Recording a microphone needs a device name (the CLI auto-detects the first audio device).", nameof(spec));
        arguments.AddRange(spec.Platform == CapturePlatform.LinuxX11
            ? ["-f", "pulse", "-i", device]
            : ["-f", "dshow", "-rtbufsize", "64M", "-audio_buffer_size", "50", "-i", $"audio={device}"]);
    }

    /// <summary>What the default playback device plays, as PulseAudio and PipeWire offer it.</summary>
    private static readonly string[] SystemSoundInput = ["-f", "pulse", "-i", "@DEFAULT_MONITOR@"];

    /// <summary>A moment of the system sound, written nowhere: tells whether it can be recorded. Linux only.</summary>
    public static IReadOnlyList<string> BuildSystemSoundProbeArguments() =>
        ["-hide_banner", "-v", "error", .. SystemSoundInput, "-t", "0.1", "-f", "null", "-"];

    /// <summary>Sound devices and the screen run on different clocks; async keeps an hour in sync.</summary>
    private const string KeepInStep = "aresample=async=1000";

    /// <summary>
    /// Both sounds in one track called [sound], each as loud as it was (amix would halve them). The
    /// limiter only acts where the two together would be too loud to fit.
    /// </summary>
    /// <param name="voice">Input of the microphone.</param>
    /// <param name="system">Input of the system sound.</param>
    /// <param name="systemFilter">What happens to the system sound before the two are mixed.</param>
    /// <param name="isMono">ffmpeg makes mono quieter when it turns it into stereo; copying the channel does not.</param>
    private static string MixFilter(string voice, string system, string systemFilter, bool isMono = false)
    {
        const string stereo = "aformat=sample_rates=48000:channel_layouts=stereo";
        return $"[{voice}]{KeepInStep}{(isMono ? ",pan=stereo|c0=c0|c1=c0" : string.Empty)},{stereo}[voice];"
            + $"[{system}]{systemFilter},{stereo}[system];"
            + "[voice][system]amix=inputs=2:normalize=0,alimiter=limit=0.95:level=disabled[sound]";
    }

    private static void AddCameraInput(List<string> arguments, RecordingSpec spec)
    {
        var device = spec.CameraDevice ?? throw new ArgumentException(
            "Recording a camera needs a device name (the CLI auto-detects the first video device).", nameof(spec));
        var isLinux = spec.Platform == CapturePlatform.LinuxX11;
        arguments.AddRange(["-f", isLinux ? "v4l2" : "dshow"]);
        if (!isLinux)
        {
            arguments.AddRange(["-rtbufsize", "256M"]);
        }

        arguments.AddRange([
            "-video_size", Size(spec.CameraWidth, spec.CameraHeight),
            "-framerate", Fmt(spec.Framerate),
            "-i", isLinux ? device : $"video={device}",
        ]);
    }

    /// <summary>BT.709 in, BT.709 written down: without the tags players guess, and reds and greens shift.</summary>
    private const string ToTaggedBt709 =
        "scale=out_color_matrix=bt709:out_range=tv,format=yuv420p,setparams=range=tv:colorspace=bt709:color_primaries=bt709:color_trc=bt709";

    /// <summary>
    /// Filters and encoder for the screen. The Windows encoder converts to BT.601 on the graphics card
    /// and mislabels the result, so the label is set by hand (measured against a color card).
    /// </summary>
    /// <param name="reportStart">Let ffmpeg say when the first frame was captured, see <see cref="ParsePictureStart"/>.</param>
    internal static void AddScreenEncoder(List<string> arguments, RecordingSpec spec, bool reportStart = false)
    {
        // H.264 needs even sides and a window can have any size: drop the odd pixel row or column.
        const string evenSize = "crop=trunc(iw/2)*2:trunc(ih/2)*2";
        var report = reportStart ? ReportStart : string.Empty;
        var fps = $"{report}fps={Fmt(spec.Framerate)}";
        var isGpu = !spec.TestPattern && spec.Platform == CapturePlatform.Windows;

        if (isGpu && spec.Method == CaptureMethod.GpuEncoded)
        {
            arguments.AddRange([
                "-vf", $"{fps},setparams=range=tv:colorspace=smpte170m:color_primaries=bt709:color_trc=bt709",
                "-c:v", "h264_mf", "-hw_encoding", "1", "-rate_control", "quality", "-quality", "70",
                "-g", Int(spec.Framerate * 2),
            ]);
            return;
        }

        arguments.AddRange(["-vf", isGpu && spec.Method == CaptureMethod.Gpu
            ? $"{fps},hwdownload,format=bgra,{evenSize},{ToTaggedBt709}"
            : $"{report}{evenSize},{ToTaggedBt709}"]);
        AddVideoEncoder(arguments, spec, preset: isGpu ? "superfast" : "veryfast");
    }

    /// <summary>
    /// The segment muxer can only start a new chunk at a keyframe, so the GOP is pinned to 2 seconds:
    /// chunks stay true to their length and the video keeps a seek-friendly keyframe every 2 seconds.
    /// </summary>
    private static void AddVideoEncoder(List<string> arguments, RecordingSpec spec, string preset = "veryfast") =>
        arguments.AddRange([
            "-c:v", "libx264", "-preset", preset, "-crf", Int(spec.Crf), "-pix_fmt", "yuv420p",
            "-g", Int(spec.Framerate * 2),
        ]);

    private static void AddChunkedOutput(List<string> arguments, RecordingSpec spec, string pattern)
    {
        arguments.AddRange(["-f", "segment", "-segment_time", Int(spec.SegmentSeconds), "-reset_timestamps", "1"]);
        if (spec.MaxDurationSeconds is { } maxDuration)
        {
            arguments.AddRange(["-t", Fmt(maxDuration)]);
        }

        arguments.Add(pattern);
    }

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Size(int width, int height) => $"{Int(width)}x{Int(height)}";

    /// <summary>A few frames through the same input, filters and encoder a recording would use, written nowhere.</summary>
    public static IReadOnlyList<string> BuildProbeArguments(RecordingSpec spec)
    {
        var arguments = new List<string> { "-hide_banner", "-v", "error" };
        AddVideoInput(arguments, spec);
        AddScreenEncoder(arguments, spec);
        arguments.AddRange(["-an", "-frames:v", "5", "-f", "null", "-"]);
        return arguments;
    }

    /// <summary>Arguments that list the machine's DirectShow video and audio devices.</summary>
    public static IReadOnlyList<string> BuildDeviceListArguments() =>
        ["-hide_banner", "-list_devices", "true", "-f", "dshow", "-i", "dummy"];

    /// <summary>
    /// Parses <c>ffmpeg -list_devices</c> stderr into devices. Device lines look like
    /// <c>[dshow @ 0000...] "Microphone Array (Intel ...)" (audio)</c>; "Alternative name" lines are skipped.
    /// </summary>
    public static IReadOnlyList<CaptureDevice> ParseDeviceList(string stderr)
    {
        var devices = new List<CaptureDevice>();
        foreach (Match match in DeviceLine().Matches(stderr))
        {
            var name = match.Groups["name"].Value;
            var isVideo = string.Equals(match.Groups["kind"].Value, "video", StringComparison.OrdinalIgnoreCase);
            devices.Add(new CaptureDevice(name, isVideo));
        }

        return devices;
    }

    /// <summary>
    /// The concat-demuxer list content that finalizes chunked recordings: one <c>file '...'</c>
    /// line per chunk, in order. Single quotes inside paths are escaped the concat way.
    /// </summary>
    public static string BuildConcatListContent(IReadOnlyList<string> chunkPaths)
    {
        var builder = new StringBuilder();
        foreach (var chunk in chunkPaths)
        {
            builder.Append("file '").Append(chunk.Replace("'", "'\\''")).Append('\'').Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>Arguments that concatenate chunked recordings into one MP4 without re-encoding.</summary>
    public static IReadOnlyList<string> BuildConcatArguments(string listFilePath, string outputPath) =>
        ["-y", "-f", "concat", "-safe", "0", "-i", listFilePath, "-c", "copy", outputPath];

    /// <summary>
    /// Like <see cref="BuildConcatArguments"/>, and mixes in the system sound. The picture is still
    /// copied. Sound that ends early is followed by silence, sound that is too long ends with the picture.
    /// </summary>
    /// <param name="voiceChannels">Channels of the microphone in the chunks; 0 when none was recorded.</param>
    public static IReadOnlyList<string> BuildConcatArguments(string listFilePath, string soundPath, int voiceChannels, string outputPath) =>
        ["-y", "-f", "concat", "-safe", "0", "-i", listFilePath,
            "-f", "s16le", "-ar", Int(SoundTrackWriter.SampleRate), "-ac", Int(SoundTrackWriter.Channels), "-i", soundPath,
            "-filter_complex", voiceChannels > 0 ? MixFilter("0:a", "1:a", "apad", isMono: voiceChannels == 1) : "[1:a]apad[sound]",
            "-map", "0:v", "-map", "[sound]", "-c:v", "copy", "-c:a", "aac", "-b:a", "192k", "-shortest", outputPath];

    /// <summary>
    /// For four seconds, print the time of day minus the time in the video for each frame. Frames can
    /// only be late, so the smallest number is when the recording began.
    /// </summary>
    private const string ReportStart = "select='if(lt(t,4),print(time(0)-t),1)',";

    /// <summary>Reads one line of <see cref="ReportStart"/> from ffmpeg's output; null for every other line.</summary>
    public static DateTimeOffset? ParsePictureStart(string line) =>
        PictureStartLine().Match(line) is { Success: true } match
        && double.TryParse(match.Groups["seconds"].Value, CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.UnixEpoch.AddSeconds(seconds)
            : null;

    [GeneratedRegex(@"^(\[Eval @ [^\]]*\] )?(?<seconds>\d{9,11}\.\d{6})$")]
    private static partial Regex PictureStartLine();

    private static string Fmt(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    [GeneratedRegex("^\\[[^\\]]*\\]\\s+\"(?<name>[^\"]+)\"\\s+\\((?<kind>video|audio)\\)\\s*$",
        RegexOptions.Multiline)]
    private static partial Regex DeviceLine();
}