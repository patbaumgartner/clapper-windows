using System.Globalization;
using System.Text;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;

namespace PatBaumgartner.Clapper.Core.Export;

/// <summary>One caption, in the time of the exported video.</summary>
public sealed record CaptionCue(double Start, double End, string Text);

/// <summary>
/// Turns the transcript into captions that fit the edited video: words that were cut are gone,
/// and everything after a cut or a speed-up moves with the picture.
/// </summary>
public static class CaptionBuilder
{
    private const int MaxCharacters = 64;
    private const double MaxSeconds = 5;
    private const double GapThatSplits = 0.8;
    private const double MinSeconds = 0.7;

    /// <summary>Builds the cues for a render plan. Pure function; the same input gives the same captions.</summary>
    public static IReadOnlyList<CaptionCue> Build(Transcript transcript, IReadOnlyList<RenderSegment> segments)
    {
        var cues = new List<CaptionCue>();
        var line = new List<CaptionCue>();

        foreach (var word in KeptWords(transcript, segments))
        {
            if (line.Count > 0 && StartsNewCue(line, word))
            {
                cues.Add(Join(line));
                line.Clear();
            }

            line.Add(word);
        }

        if (line.Count > 0)
        {
            cues.Add(Join(line));
        }

        return KeepReadable(cues);
    }

    /// <summary>SubRip text, the format YouTube and most players read.</summary>
    public static string ToSrt(IReadOnlyList<CaptionCue> cues)
    {
        var builder = new StringBuilder();
        for (var i = 0; i < cues.Count; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"{i + 1}\n");
            builder.Append(CultureInfo.InvariantCulture, $"{Timestamp(cues[i].Start, ',')} --> {Timestamp(cues[i].End, ',')}\n");
            builder.Append(Wrap(cues[i].Text)).Append("\n\n");
        }

        return builder.ToString();
    }

    /// <summary>WebVTT text, the format browsers read.</summary>
    public static string ToVtt(IReadOnlyList<CaptionCue> cues)
    {
        var builder = new StringBuilder("WEBVTT\n\n");
        foreach (var cue in cues)
        {
            builder.Append(CultureInfo.InvariantCulture, $"{Timestamp(cue.Start, '.')} --> {Timestamp(cue.End, '.')}\n");
            builder.Append(Wrap(cue.Text).Replace("&", "&amp;").Replace("<", "&lt;")).Append("\n\n");
        }

        return builder.ToString();
    }

    private static IEnumerable<CaptionCue> KeptWords(Transcript transcript, IReadOnlyList<RenderSegment> segments)
    {
        foreach (var word in transcript.Words.Where(w => !string.IsNullOrWhiteSpace(w.Text)).OrderBy(w => w.Start))
        {
            var middle = (word.Start + word.End) / 2;
            if (!segments.Any(s => middle >= s.SourceStart && middle < s.SourceEnd))
            {
                continue;
            }

            var start = TimelineCompiler.MapToOutputTime(segments, word.Start);
            var end = TimelineCompiler.MapToOutputTime(segments, word.End);
            yield return new CaptionCue(start, Math.Max(start, end), word.Text.Trim());
        }
    }

    private static bool StartsNewCue(List<CaptionCue> line, CaptionCue next)
    {
        var last = line[^1];
        var length = Writing.Width(Writing.Join(line.Select(w => w.Text).Append(next.Text)));
        return Writing.EndsSentence(last.Text)
            || length > MaxCharacters
            || next.Start - last.End > GapThatSplits
            || next.End - line[0].Start > MaxSeconds;
    }

    private static CaptionCue Join(List<CaptionCue> line) =>
        new(line[0].Start, line[^1].End, Writing.Join(line.Select(w => w.Text)));

    /// <summary>Holds very short cues long enough to read, without running into the next one.</summary>
    private static List<CaptionCue> KeepReadable(List<CaptionCue> cues)
    {
        for (var i = 0; i < cues.Count; i++)
        {
            var end = Math.Max(cues[i].End, cues[i].Start + MinSeconds);
            if (i + 1 < cues.Count)
            {
                end = Math.Min(end, cues[i + 1].Start);
            }

            cues[i] = cues[i] with { End = end };
        }

        return cues.Where(c => c.End > c.Start).ToList();
    }

    /// <summary>Breaks a long caption into two lines of similar length.</summary>
    private static string Wrap(string text)
    {
        if (Writing.Width(text) <= MaxCharacters / 2 + 6)
        {
            return text;
        }

        // After a space, or after a mark where the script has no spaces, or between any two of its characters.
        var middle = text.Length / 2;
        var breakAt = Enumerable.Range(1, text.Length - 1)
            .Where(i => text[i] == ' ' || CanBreakBefore(text, i))
            .OrderBy(i => Math.Abs(i - middle) + (text[i] == ' ' || Writing.Punctuation.Contains(text[i - 1]) ? 0 : text.Length / 6))
            .DefaultIfEmpty(-1)
            .First();
        return breakAt < 0 ? text : text[..breakAt] + "\n" + text[breakAt..].TrimStart();
    }

    private static bool CanBreakBefore(string text, int i) =>
        Writing.IsUnspaced(text[i - 1]) && Writing.IsUnspaced(text[i])
        && !Writing.Punctuation.Contains(text[i])
        && !char.IsLowSurrogate(text[i])
        && char.GetUnicodeCategory(text[i]) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark);

    private static string Timestamp(double seconds, char separator)
    {
        var time = TimeSpan.FromMilliseconds(Math.Round(Math.Max(0, seconds) * 1000));
        return string.Create(CultureInfo.InvariantCulture,
            $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}{separator}{time.Milliseconds:000}");
    }
}
