using System.Globalization;
using System.Text;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;

namespace PatBaumgartner.Clapper.Core.Export;

/// <summary>One rendered take on its way into a joined video.</summary>
/// <param name="Path">The rendered file: H.264 picture, uncompressed sound.</param>
/// <param name="Duration">Seconds it takes up in the joined video, a whole number of frames.</param>
/// <param name="Channels">Channels of its sound, 0 when it has none.</param>
public sealed record JoinPart(string Path, double Duration, int Channels);

/// <summary>A take's place in the joined video: what comes from it, and what its times are measured in.</summary>
public sealed record TakeSpan(
    string Title,
    double Duration,
    IReadOnlyList<RenderSegment> Segments,
    IReadOnlyList<(double At, string Title)> Chapters,
    IReadOnlyList<CaptionCue> Captions);

/// <summary>
/// Puts rendered takes behind each other. The picture is copied as it is. The sound is fitted to the
/// length of each take's picture and compressed once at the end: every compressed piece starts and
/// ends with a little padding, and with each join the sound would run further behind.
/// Pure functions, like <see cref="FfmpegCommandBuilder"/>.
/// </summary>
public static class TakeJoin
{
    private const double SameMoment = 0.05;

    /// <summary>
    /// The chapters of the joined video. Chapters somebody made stay as they are, moved to where
    /// their take begins. Without any, each take becomes a chapter with its title.
    /// </summary>
    public static IReadOnlyList<(double At, string Title)> Chapters(IReadOnlyList<TakeSpan> takes)
    {
        var made = new List<(double At, string Title)>();
        var titles = new List<(double At, string Title)>();
        var start = 0.0;

        foreach (var take in takes)
        {
            // A chapter whose footage was cut off the end would otherwise name the start of the next take.
            made.AddRange(take.Chapters
                .Select(c => (At: TimelineCompiler.MapToOutputTime(take.Segments, c.At), c.Title))
                .Where(c => c.At < take.Duration - SameMoment)
                .Select(c => (start + c.At, c.Title)));
            titles.Add((start, string.IsNullOrWhiteSpace(take.Title) ? $"Take {Int(titles.Count + 1)}" : take.Title));
            start += take.Duration;
        }

        return TimelineCompiler.TidyChapters(made.Count > 0 ? made : titles);
    }

    /// <summary>The captions of all takes in the time of the joined video.</summary>
    public static IReadOnlyList<CaptionCue> Captions(IReadOnlyList<TakeSpan> takes)
    {
        var cues = new List<CaptionCue>();
        var start = 0.0;
        foreach (var take in takes)
        {
            // Short captions are held a moment longer, but not into the next take.
            cues.AddRange(take.Captions
                .Where(c => c.Start < take.Duration)
                .Select(c => c with { Start = start + c.Start, End = start + Math.Min(c.End, take.Duration) }));
            start += take.Duration;
        }

        return cues;
    }

    /// <summary>A length rounded to whole frames, so the frames of the next take stay on the same beat.</summary>
    public static double WholeFrames(double seconds, int framerate) =>
        Math.Max(1, Math.Round(seconds * framerate)) / framerate;

    /// <summary>List file for ffmpeg's concat demuxer. File names are relative to the list.</summary>
    public static string BuildList(IReadOnlyList<JoinPart> parts)
    {
        var builder = new StringBuilder("ffconcat version 1.0\n");
        foreach (var part in parts)
        {
            builder.Append("file '").Append(Path.GetFileName(part.Path)).Append("'\n");
            builder.Append("duration ").Append(Seconds(part.Duration)).Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>Arguments that join the parts into the finished file.</summary>
    /// <param name="listPath">File with the content of <see cref="BuildList"/>, next to the parts.</param>
    /// <param name="chaptersPath">ffmetadata file, or null for none.</param>
    public static IReadOnlyList<string> BuildArguments(
        IReadOnlyList<JoinPart> parts, string listPath, string? chaptersPath, ExportProfile profile, string outputPath)
    {
        var arguments = new List<string> { "-y", "-f", "concat", "-i", listPath };
        if (profile.IsGif)
        {
            arguments.AddRange(["-filter_complex", $"[0:v]{FfmpegCommandBuilder.GifPalette}[vout]", "-map", "[vout]", "-loop", "0", outputPath]);
            return arguments;
        }

        var hasAudio = parts.Any(p => p.Channels > 0);
        var inputs = 1;
        string? audio = null;
        if (hasAudio)
        {
            audio = JoinAudio();
        }

        if (chaptersPath is not null)
        {
            arguments.AddRange(["-i", chaptersPath, "-map_metadata", Int(inputs), "-map_chapters", Int(inputs)]);
        }

        if (audio is not null)
        {
            arguments.AddRange(["-filter_complex", audio]);
        }

        arguments.AddRange(["-map", "0:v", "-c:v", "copy"]);
        if (hasAudio)
        {
            arguments.AddRange(["-map", "[aout]", .. FfmpegCommandBuilder.SoundCodec(parts.Max(p => p.Channels))]);
        }

        arguments.AddRange(["-movflags", "+faststart", outputPath]);
        return arguments;

        string JoinAudio()
        {
            var isMono = parts.All(p => p.Channels <= 1);
            var layout = isMono ? "mono" : "stereo";
            var filters = new List<string>();
            for (var i = 0; i < parts.Count; i++)
            {
                var end = $"atrim=end={Seconds(parts[i].Duration)}";
                if (parts[i].Channels == 0)
                {
                    filters.Add($"anullsrc=r=48000:cl={layout},{end}[a{Int(i)}]");
                    continue;
                }

                // ffmpeg makes a mono voice quieter when it spreads it over two channels; pan keeps it as loud.
                var spread = !isMono && parts[i].Channels == 1 ? "pan=stereo|c0=c0|c1=c0," : string.Empty;
                arguments.AddRange(["-i", parts[i].Path]);
                filters.Add($"[{Int(inputs++)}:a]{spread}aresample=48000,aformat=channel_layouts={layout},apad,{end}[a{Int(i)}]");
            }

            filters.Add(string.Concat(parts.Select((_, i) => $"[a{Int(i)}]")) + $"concat=n={Int(parts.Count)}:v=0:a=1[aout]");
            return string.Join(';', filters);
        }
    }

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Seconds(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
