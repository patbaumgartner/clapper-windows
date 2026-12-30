using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Clapper.Core.Recording;

/// <summary>
/// Builds the ffmpeg argument lists for recording. Pure functions of their inputs, so the whole
/// recording surface is testable without a camera, a microphone or a desktop:
/// <list type="bullet">
/// <item>screen via gdigrab (whole desktop or one window), or a synthetic test pattern via lavfi;</item>
/// <item>microphone and camera via DirectShow;</item>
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
    /// <param name="cameraOutputPath">Where the camera file goes; null when no camera is recorded.</param>
    public static IReadOnlyList<string> BuildRecordArguments(RecordingSpec spec, string segmentPattern, string? cameraOutputPath)
    {
        if (!spec.RecordScreen && !spec.TestPattern)
        {
            throw new ArgumentException("A recording needs a screen or a test pattern as its video source.", nameof(spec));
        }

        if (spec.RecordCamera && cameraOutputPath is null)
        {
            throw new ArgumentException("Recording a camera needs an output path for the camera file.", nameof(spec));
        }

        var arguments = new List<string> { "-y", "-hide_banner" };
        var nextInput = 0;
        var videoInput = -1;
        var audioInput = -1;
        var cameraInput = -1;

        // --- video source -------------------------------------------------
        if (spec.TestPattern)
        {
            var size = spec.Width is { } w && spec.Height is { } h
                ? $"{w.ToString(CultureInfo.InvariantCulture)}x{h.ToString(CultureInfo.InvariantCulture)}"
                : "1280x720";

            // -re paces the synthetic source to real time, exactly like a screen or camera does.
            // Without it, testsrc2 generates content at encoding speed (hundreds of times real
            // time), which would make chunk boundaries and durations meaningless.
            arguments.AddRange(["-re", "-f", "lavfi", "-i", $"testsrc2=size={size}:rate={Fmt(spec.Framerate)}"]);
            videoInput = nextInput++;
        }
        else
        {
            arguments.AddRange(["-f", "gdigrab", "-framerate", Fmt(spec.Framerate)]);
            if (spec.Width is { } w && spec.Height is { } h)
            {
                arguments.AddRange(["-video_size", $"{w.ToString(CultureInfo.InvariantCulture)}x{h.ToString(CultureInfo.InvariantCulture)}"]);
            }

            arguments.AddRange(spec.WindowTitle is { } window
                ? ["-i", $"title={window}"]
                : ["-i", "desktop"]);
            videoInput = nextInput++;
        }

        // --- audio source -------------------------------------------------
        if (spec.RecordMic)
        {
            if (spec.TestPattern)
            {
                // A tone stands in for the microphone: the audio pipeline is exercised, no room noise is recorded.
                arguments.AddRange(["-f", "lavfi", "-i", "sine=frequency=440:sample_rate=44100"]);
            }
            else
            {
                var device = spec.MicDevice ?? throw new ArgumentException(
                    "Recording a microphone needs a device name (the CLI auto-detects the first audio device).", nameof(spec));
                arguments.AddRange(["-f", "dshow", "-i", $"audio={device}"]);
            }

            audioInput = nextInput++;
        }

        // --- camera source ------------------------------------------------
        if (spec.RecordCamera)
        {
            var device = spec.CameraDevice ?? throw new ArgumentException(
                "Recording a camera needs a device name (the CLI auto-detects the first video device).", nameof(spec));
            arguments.AddRange([
                "-f", "dshow",
                "-video_size", $"{spec.CameraWidth.ToString(CultureInfo.InvariantCulture)}x{spec.CameraHeight.ToString(CultureInfo.InvariantCulture)}",
                "-framerate", Fmt(spec.Framerate),
                "-i", $"video={device}",
            ]);
            cameraInput = nextInput++;
        }

        // --- main output: the take, chunked for crash safety --------------
        arguments.AddRange(["-map", $"{videoInput.ToString(CultureInfo.InvariantCulture)}:v"]);
        if (audioInput >= 0)
        {
            arguments.AddRange(["-map", $"{audioInput.ToString(CultureInfo.InvariantCulture)}:a"]);
        }

        arguments.AddRange(["-c:v", "libx264", "-preset", "veryfast", "-crf", spec.Crf.ToString(CultureInfo.InvariantCulture), "-pix_fmt", "yuv420p"]);

        // The segment muxer can only start a new chunk at a keyframe, so the GOP is pinned to
        // 2 seconds: chunk boundaries (segment_time) then land on keyframes, chunks stay true to
        // their length, and the final video keeps a seek-friendly keyframe every 2s.
        arguments.AddRange(["-g", (spec.Framerate * 2).ToString(CultureInfo.InvariantCulture)]);

        if (audioInput >= 0)
        {
            arguments.AddRange(["-c:a", "aac", "-b:a", "192k"]);
        }
        else
        {
            arguments.Add("-an");
        }

        arguments.AddRange(["-f", "segment", "-segment_time", spec.SegmentSeconds.ToString(CultureInfo.InvariantCulture), "-reset_timestamps", "1"]);
        if (spec.MaxDurationSeconds is { } maxDuration)
        {
            arguments.AddRange(["-t", Fmt(maxDuration)]);
        }

        arguments.Add(segmentPattern);

        // --- camera output: its own file, same encoder settings ------------
        if (spec.RecordCamera)
        {
            arguments.AddRange([
                "-map", $"{cameraInput.ToString(CultureInfo.InvariantCulture)}:v",
                "-c:v", "libx264", "-preset", "veryfast", "-crf", spec.Crf.ToString(CultureInfo.InvariantCulture), "-pix_fmt", "yuv420p",
                "-g", (spec.Framerate * 2).ToString(CultureInfo.InvariantCulture),
                "-an",
            ]);
            if (spec.MaxDurationSeconds is { } cameraMaxDuration)
            {
                arguments.AddRange(["-t", Fmt(cameraMaxDuration)]);
            }

            arguments.Add(cameraOutputPath!);
        }

        return arguments;
    }

    /// <summary>Arguments that list the machine's DirectShow video and audio devices.</summary>
    public static IReadOnlyList<string> BuildDeviceListArguments() =>
        ["-hide_banner", "-list_devices", "true", "-f", "dshow", "-i", "dummy"];

    /// <summary>
    /// Parses <c>ffmpeg -list_devices</c> stderr into devices. Device lines look like
    /// <c>[dshow @ 0000...] "Microphone Array (Intel ...)" (audio)</c>; "Alternative name" lines are skipped.
    /// </summary>
    public static IReadOnlyList<DshowDevice> ParseDeviceList(string stderr)
    {
        var devices = new List<DshowDevice>();
        foreach (Match match in DeviceLine().Matches(stderr))
        {
            var name = match.Groups["name"].Value;
            var isVideo = string.Equals(match.Groups["kind"].Value, "video", StringComparison.OrdinalIgnoreCase);
            devices.Add(new DshowDevice(name, isVideo));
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

    private static string Fmt(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    [GeneratedRegex("^\\[[^\\]]*\\]\\s+\"(?<name>[^\"]+)\"\\s+\\((?<kind>video|audio)\\)\\s*$",
        RegexOptions.Multiline)]
    private static partial Regex DeviceLine();
}