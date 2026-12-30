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
    /// <param name="titles">Accepted title overlays (lower thirds); null or empty renders none.</param>
    /// <param name="brandKit">Optional brand kit: letterbox color and title styling.</param>
    public static IReadOnlyList<string> BuildExportArguments(
        string inputPath,
        IReadOnlyList<RenderSegment> segments,
        ExportProfile profile,
        string outputPath,
        int sourceWidth,
        int sourceHeight,
        bool hasAudio,
        IReadOnlyList<EditProposal>? titles = null,
        BrandKit? brandKit = null)
    {
        if (segments.Count == 0)
        {
            throw new ArgumentException("A render plan needs at least one segment.", nameof(segments));
        }

        var brandColor = BrandColor(brandKit);
        var titleList = (titles ?? []).Where(t => t.Kind == EditKind.Title && !string.IsNullOrWhiteSpace(t.Text)).ToList();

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
            filters.Add($"[{videoLabel}]scale={profile.Width}:{profile.Height}:force_original_aspect_ratio=decrease:flags=lanczos,pad={profile.Width}:{profile.Height}:(ow-iw)/2:(oh-ih)/2:color={brandColor},fps=30[v{index}]");

            // Titles: lower-third text overlays whose window is mapped into this segment's output time.
            // Multiple titles chain: each reads the previous filter's output.
            var concatVideoLabel = $"v{index}";
            var titleNumber = 0;
            foreach (var title in titleList)
            {
                var overlay = BuildTitleFilter(title, segment, profile, brandKit);
                if (overlay is null)
                {
                    continue;
                }

                var outputLabel = $"vt{index}_{titleNumber:00}";
                filters.Add($"[{concatVideoLabel}]{overlay}[{outputLabel}]");
                concatVideoLabel = outputLabel;
                titleNumber++;
            }

            concatInputs.Add($"[{concatVideoLabel}]");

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

    /// <summary>
    /// Arguments that embed a chapter file into an already-rendered MP4 without re-encoding
    /// (stream copy). Verified against ffmpeg 9: the result reports the chapters via ffprobe.
    ///
    /// Note: the MP4 muxer stores chapters in a small <c>bin_data</c> metadata track (that is how
    /// the QuickTime chapter spec works). Players and YouTube ignore the track for playback and
    /// read the chapters from it — this is expected, not corruption.
    /// </summary>
    public static IReadOnlyList<string> BuildChapterMuxArguments(string videoPath, string chaptersPath, string outputPath) =>
    [
        "-y",
        "-i", videoPath,
        "-i", chaptersPath,
        "-map_metadata", "1",
        "-map_chapters", "1",
        "-codec", "copy",
        outputPath,
    ];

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

    /// <summary>
    /// Builds one drawtext lower-third filter for a title whose window overlaps <paramref name="segment"/>,
    /// or null when the title does not meaningfully overlap it. The title's source-time window is mapped
    /// into the segment's output time (cuts remove footage, speed-ups compress it).
    /// </summary>
    internal static string? BuildTitleFilter(EditProposal title, RenderSegment segment, ExportProfile profile, BrandKit? brandKit)
    {
        if (string.IsNullOrWhiteSpace(title.Text))
        {
            return null;
        }

        var overlapStart = Math.Max(title.Start, segment.SourceStart);
        var overlapEnd = Math.Min(title.End, segment.SourceEnd);
        if (overlapEnd - overlapStart < 0.05)
        {
            return null;
        }

        var localStart = Math.Max(0, (overlapStart - segment.SourceStart) / segment.Speed);
        var localEnd = Math.Min(segment.OutputDuration, (overlapEnd - segment.SourceStart) / segment.Speed);
        if (localEnd - localStart < 0.05)
        {
            return null;
        }

        var fontSize = Math.Max(18, profile.Height / 18);
        var boxBorder = Math.Max(6, fontSize / 3);
        var margin = Math.Max(12, profile.Height / 14);
        var boxColor = BrandColor(brandKit) + "@0.55";

        var font = ResolveTitleFont();
        var fontPart = font is null ? string.Empty : $"fontfile={QuoteFilterValue(font)}:";

        return "drawtext=" + fontPart +
            $"text={EscapeDrawText(title.Text!)}" +
            $":fontsize={fontSize.ToString(CultureInfo.InvariantCulture)}" +
            ":fontcolor=white:box=1" +
            $":boxcolor={boxColor}" +
            $":boxborderw={boxBorder.ToString(CultureInfo.InvariantCulture)}" +
            ":x=(w-text_w)/2" +
            $":y=h-th-{margin.ToString(CultureInfo.InvariantCulture)}" +
            $":enable='between(t,{Fmt(localStart)},{Fmt(localEnd)})'";
    }

    /// <summary>
    /// The brand's primary color as an ffmpeg color literal ("0xRRGGBB"), or black when no valid
    /// brand kit color is set. Used for letterbox bars and title boxes.
    /// </summary>
    internal static string BrandColor(BrandKit? brandKit)
    {
        var hex = brandKit?.PrimaryColor;
        if (hex is { Length: 7 } value && value[0] == '#' && value[1..].All(Uri.IsHexDigit))
        {
            return "0x" + value[1..].ToUpperInvariant();
        }

        return "black";
    }

    /// <summary>
    /// Escapes title text for ffmpeg's drawtext filter. The value is single-quoted (the filtergraph
    /// parser then treats its contents literally); inside, a literal backslash becomes "\\" and a
    /// literal quote becomes '\''. A "%" that starts a "%{...}" expansion is a documented limitation:
    /// title text should not contain filter expansion syntax.
    /// </summary>
    internal static string EscapeDrawText(string text)
    {
        var escaped = text.Replace("\\", "\\\\").Replace("'", "'\\''");
        return "'" + escaped + "'";
    }

    private static string QuoteFilterValue(string value) => "'" + value.Replace("'", "'\\''") + "'";

    /// <summary>
    /// A bold system font for titles, resolved at build time. When nothing is found, drawtext falls
    /// back to its own default (fontconfig), which is fine on most builds.
    /// </summary>
    internal static string? ResolveTitleFont()
    {
        foreach (var candidate in new[]
        {
            @"C:\Windows\Fonts\segoeuib.ttf", // Segoe UI Bold — every Windows 10/11 install
            @"C:\Windows\Fonts\arialbd.ttf",  // Arial Bold fallback
            "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf", // Ubuntu CI
            "/usr/share/fonts/TTF/DejaVuSans-Bold.ttf",             // Arch
            "/System/Library/Fonts/Supplemental/Arial Bold.ttf",    // macOS dev machines
        })
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static int Even(double value)
    {
        var rounded = (int)Math.Round(value, MidpointRounding.AwayFromZero);
        return rounded % 2 == 0 ? rounded : rounded + 1;
    }

    private static string Fmt(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
