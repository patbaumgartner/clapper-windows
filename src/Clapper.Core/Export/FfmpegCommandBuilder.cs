using System.Globalization;
using Clapper.Core.Domain;
using Clapper.Core.Editing;

namespace Clapper.Core.Export;

/// <summary>
/// Builds the ffmpeg command line that renders accepted edits into a final video.
/// Every render segment becomes a trim/setpts slice, zooms become crops, blurs become
/// a cropped boxblur overlaid back on the frame, and slices are concatenated.
/// Keeping this as a pure function of its inputs makes the whole pipeline testable.
/// </summary>
public static class FfmpegCommandBuilder
{
    /// <summary>Arguments for probing a media file (duration, resolution, streams).</summary>
    public static IReadOnlyList<string> BuildProbeArguments(string mediaPath) =>
    [
        "-v", "error",
        "-print_format", "json",
        "-show_format",
        "-show_streams",
        mediaPath,
    ];

    /// <summary>
    /// Builds the full ffmpeg argument list for exporting.
    /// </summary>
    /// <param name="inputPath">Path to the recorded take (single input for v1).</param>
    /// <param name="segments">Render plan from <see cref="TimelineCompiler.Compile"/>.</param>
    /// <param name="profile">Target resolution.</param>
    /// <param name="outputPath">Where to write the final file.</param>
    /// <param name="sourceWidth">Width of the source video in pixels.</param>
    /// <param name="sourceHeight">Height of the source video in pixels.</param>
    /// <param name="hasAudio">True when the source has an audio stream.</param>
    public static IReadOnlyList<string> BuildExportArguments(
        string inputPath,
        IReadOnlyList<RenderSegment> segments,
        ExportProfile profile,
        string outputPath,
        int sourceWidth,
        int sourceHeight,
        bool hasAudio)
    {
        if (segments.Count == 0)
        {
            throw new ArgumentException("A render plan needs at least one segment.", nameof(segments));
        }

        var filters = new List<string>();

        // concat consumes its inputs interleaved per segment: video first, then audio.
        var concatInputs = new List<string>();

        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            var index = i.ToString(CultureInfo.InvariantCulture);
            var start = Fmt(segment.SourceStart);
            var end = Fmt(segment.SourceEnd);
            var speed = segment.Speed;
            var retimed = Math.Abs(speed - 1.0) > 0.0001;

            // Video slice: trim, then retime for speed changes.
            var slice = $"[0:v]trim=start={start}:end={end},setpts=(PTS-STARTPTS)" + (retimed ? $"/{Fmt(speed)}" : string.Empty);
            var sliceLabel = $"t{index}";
            filters.Add(slice + "[" + sliceLabel + "]");

            // Blur: crop the region, blur it, overlay it back on the frame.
            var videoLabel = sliceLabel;
            if (segment.Blur is { } blur)
            {
                var (cx, cy, cw, ch) = PixelRegion(blur, sourceWidth, sourceHeight);
                filters.Add($"[{sliceLabel}]split[base{index}][fg{index}]");
                filters.Add($"[fg{index}]crop={cw}:{ch}:{cx}:{cy},boxblur=luma_radius=20:luma_power=1[fgb{index}]");
                filters.Add($"[base{index}][fgb{index}]overlay={cx}:{cy}[blur{index}]");
                videoLabel = $"blur{index}";
            }

            // Zoom: crop to the region; the scale below then fits it to the target frame.
            if (segment.Zoom is { } zoom)
            {
                var (cx, cy, cw, ch) = PixelRegion(zoom, sourceWidth, sourceHeight);
                filters.Add($"[{videoLabel}]crop={cw}:{ch}:{cx}:{cy}[zoom{index}]");
                videoLabel = $"zoom{index}";
            }

            // Fit into the target frame, letterboxed when the aspect ratios differ.
            filters.Add($"[{videoLabel}]scale={profile.Width}:{profile.Height}:force_original_aspect_ratio=decrease:flags=lanczos,pad={profile.Width}:{profile.Height}:(ow-iw)/2:(oh-ih)/2:color=black,fps=30[v{index}]");
            concatInputs.Add($"[v{index}]");

            if (hasAudio)
            {
                var audio = $"[0:a]atrim=start={start}:end={end},asetpts=PTS-STARTPTS" +
                    (retimed ? $",atempo={Fmt(Math.Clamp(speed, 0.5, 100.0))}" : string.Empty) +
                    $"[a{index}]";
                filters.Add(audio);
                concatInputs.Add($"[a{index}]");
            }
        }

        var join = hasAudio
            ? $"{string.Concat(concatInputs)}concat=n={segments.Count.ToString(CultureInfo.InvariantCulture)}:v=1:a=1[vout][aout]"
            : $"{string.Concat(concatInputs)}concat=n={segments.Count.ToString(CultureInfo.InvariantCulture)}:v=1:a=0[vout]";
        filters.Add(join);

        var arguments = new List<string>
        {
            "-y",
            "-i", inputPath,
            "-filter_complex", string.Join(';', filters),
            "-map", "[vout]",
        };

        if (hasAudio)
        {
            arguments.AddRange(["-map", "[aout]"]);
        }

        arguments.AddRange(
        [
            "-c:v", "libx264",
            "-preset", "medium",
            "-crf", "20",
            "-pix_fmt", "yuv420p",
        ]);

        if (hasAudio)
        {
            arguments.AddRange(["-c:a", "aac", "-b:a", "192k"]);
        }

        arguments.AddRange(["-movflags", "+faststart", outputPath]);
        return arguments;
    }

    /// <summary>Converts a normalized region to even pixel coordinates for ffmpeg's crop filter.</summary>
    internal static (int X, int Y, int Width, int Height) PixelRegion(EditRegion region, int sourceWidth, int sourceHeight)
    {
        var clamped = region.Clamped();
        var x = Even(clamped.X * sourceWidth);
        var y = Even(clamped.Y * sourceHeight);
        var w = Even(clamped.Width * sourceWidth);
        var h = Even(clamped.Height * sourceHeight);

        // Keep the region inside the frame, with at least a 2px crop box.
        x = Math.Clamp(x, 0, Math.Max(0, sourceWidth - 2));
        y = Math.Clamp(y, 0, Math.Max(0, sourceHeight - 2));
        w = Math.Min(w, sourceWidth - x);
        h = Math.Min(h, sourceHeight - y);
        return (x, y, Math.Max(2, w), Math.Max(2, h));
    }

    private static int Even(double value)
    {
        var rounded = (int)Math.Round(value, MidpointRounding.AwayFromZero);
        return rounded % 2 == 0 ? rounded : rounded + 1;
    }

    private static string Fmt(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
