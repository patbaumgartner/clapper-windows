using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PatBaumgartner.Clapper.Core.Export;

/// <summary>
/// Writes and reads ffmpeg's ffmetadata chapter files, the format ffmpeg uses to embed
/// chapters into MP4/MKV containers. Verified against ffmpeg 9: muxing a rendered export with
/// <c>-map_metadata 1 -map_chapters 1 -codec copy</c> produces a file ffprobe reports chapters for.
/// </summary>
public static class ChapterFile
{
    /// <summary>
    /// Builds the ffmetadata content for one chapter list. Times are source/output seconds and are
    /// written as milliseconds (TIMEBASE=1/1000). Chapters are clamped to be ordered and non-empty;
    /// a chapter with no title is skipped.
    /// </summary>
    public static string BuildContent(IReadOnlyList<(double At, string Title)> chapters, double durationSeconds)
    {
        var durationMs = Math.Max(1, (long)Math.Round(durationSeconds * 1000));

        // Sort defensively (callers normally pass ordered chapters) so the file is always
        // time-ordered, then collect unique start times so each chapter ends where the next begins.
        var ordered = chapters
            .Where(c => !string.IsNullOrWhiteSpace(c.Title))
            .OrderBy(c => c.At)
            .ToList();

        var starts = new List<long>();
        var titles = new List<string>();
        foreach (var (at, title) in ordered)
        {
            var startMs = Math.Clamp((long)Math.Round(at * 1000), 0, durationMs);
            if (starts.Count > 0 && startMs <= starts[^1])
            {
                continue; // duplicate start: keep the first occurrence
            }

            starts.Add(startMs);
            titles.Add(SanitizeTitle(title));
        }

        var builder = new StringBuilder();
        builder.Append(";FFMETADATA1\n");

        for (var i = 0; i < starts.Count; i++)
        {
            var endMs = i + 1 < starts.Count ? starts[i + 1] : durationMs;
            builder.Append('\n');
            builder.Append("[CHAPTER]\n");
            builder.Append("TIMEBASE=1/1000\n");
            builder.Append("START=").Append(starts[i].ToString(CultureInfo.InvariantCulture)).Append('\n');
            builder.Append("END=").Append(Math.Max(endMs, starts[i] + 1).ToString(CultureInfo.InvariantCulture)).Append('\n');
            builder.Append("title=").Append(Escape(titles[i])).Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>Writes the chapter file to disk (UTF-8, no BOM — ffmpeg requires no BOM).</summary>
    public static void Write(string path, IReadOnlyList<(double At, string Title)> chapters, double durationSeconds) =>
        File.WriteAllText(path, BuildContent(chapters, durationSeconds), new UTF8Encoding(false));

    /// <summary>Reads chapters back from an ffmetadata file. Used by tests and by inspection tooling.</summary>
    public static IReadOnlyList<(double At, string Title)> Read(string path)
    {
        var chapters = new List<(double, string)>();
        double? start = null;
        string? title = null;

        foreach (var rawLine in File.ReadLines(path))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith(';'))
            {
                continue;
            }

            if (line.Equals("[CHAPTER]", StringComparison.OrdinalIgnoreCase))
            {
                if (start is { } s)
                {
                    chapters.Add((s / 1000.0, title ?? string.Empty));
                }

                start = null;
                title = null;
                continue;
            }

            var separator = line.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }

            var key = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();

            if (key.Equals("START", StringComparison.OrdinalIgnoreCase) &&
                double.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var startMs))
            {
                start = startMs;
            }
            else if (key.Equals("title", StringComparison.OrdinalIgnoreCase))
            {
                title = Unescape(value);
            }
        }

        if (start is { } lastStart)
        {
            chapters.Add((lastStart / 1000.0, title ?? string.Empty));
        }

        return chapters;
    }

    /// <summary>ffmetadata gives '=', ';', '#' and '\\' a meaning; a title such as "C#; part 2" needs them escaped.</summary>
    private static string Escape(string title) =>
        string.Concat(title.Select(c => c is '=' or ';' or '#' or '\\' ? $"\\{c}" : c.ToString()));

    private static string Unescape(string value) => Regex.Replace(value, @"\\(.)", "$1");

    /// <summary>Chapter titles must be single-line; newlines and control characters become spaces.</summary>
    internal static string SanitizeTitle(string title)
    {
        var builder = new StringBuilder(title.Length);
        foreach (var c in title)
        {
            builder.Append(char.IsControl(c) || c is '\n' or '\r' ? ' ' : c);
        }

        return builder.ToString().Trim();
    }
}