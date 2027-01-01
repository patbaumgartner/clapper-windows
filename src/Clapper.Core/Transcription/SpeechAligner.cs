using System.Globalization;
using System.Text.RegularExpressions;
using PatBaumgartner.Clapper.Core.Domain;

namespace PatBaumgartner.Clapper.Core.Transcription;

/// <summary>
/// Corrects whisper's word times against the sound itself. Whisper knows the words well but often
/// ends the last one before a pause up to half a second early, and a pause cut placed there would
/// clip it. ffmpeg's silence detection knows nothing about words but hears exactly when speech stops.
/// </summary>
public static partial class SpeechAligner
{
    private const double TooShortToBeSpoken = 0.02;

    /// <summary>How far a word may be moved. A silence further away belongs to another word.</summary>
    private const double MaxShift = 0.8;

    /// <summary>ffmpeg filter that reports silences; quiet enough for a normal room, short enough for a breath.</summary>
    public const string SilenceFilter = "silencedetect=noise=-38dB:duration=0.3";

    /// <summary>Reads the silences ffmpeg reported for <see cref="SilenceFilter"/>.</summary>
    public static IReadOnlyList<SilenceGap> ParseSilences(string ffmpegOutput)
    {
        var silences = new List<SilenceGap>();
        double? start = null;
        foreach (Match match in SilenceLine().Matches(ffmpegOutput))
        {
            var time = double.Parse(match.Groups["time"].Value, CultureInfo.InvariantCulture);
            if (match.Groups["edge"].Value == "start")
            {
                start = Math.Max(0, time);
            }
            else if (start is { } from)
            {
                silences.Add(new SilenceGap(from, time));
                start = null;
            }
        }

        return silences;
    }

    /// <summary>Moves word ends to where silence really begins, and word starts to where it really ends.</summary>
    public static List<TranscriptWord> Align(IReadOnlyList<TranscriptWord> words, IReadOnlyList<SilenceGap> silences)
    {
        var aligned = SpreadCollapsedWords(words);
        foreach (var silence in silences)
        {
            var next = aligned.FindIndex(w => (w.Start + w.End) / 2 > (silence.Start + silence.End) / 2);
            var last = next < 0 ? aligned.Count - 1 : next - 1;

            if (last >= 0 && Math.Abs(aligned[last].End - silence.Start) <= MaxShift && silence.Start > aligned[last].Start)
            {
                aligned[last] = With(aligned[last], aligned[last].Start, silence.Start);
            }

            if (next >= 0 && Math.Abs(aligned[next].Start - silence.End) <= MaxShift && silence.End < aligned[next].End)
            {
                aligned[next] = With(aligned[next], silence.End, aligned[next].End);
            }
        }

        return aligned;
    }

    /// <summary>
    /// After a pause whisper often puts several words at one instant and gives all the time to the
    /// last one. They share that time by length instead, so each one can be found and cut.
    /// </summary>
    private static List<TranscriptWord> SpreadCollapsedWords(IReadOnlyList<TranscriptWord> words)
    {
        var result = new List<TranscriptWord>(words.Count);
        for (var first = 0; first < words.Count;)
        {
            var last = first;
            while (last < words.Count - 1 && words[last].End - words[last].Start < TooShortToBeSpoken)
            {
                last++;
            }

            var start = words[first].Start;
            var duration = Math.Max(0, words[last].End - start);
            var letters = words.Skip(first).Take(last - first + 1).Sum(w => w.Text.Length);
            foreach (var word in words.Skip(first).Take(last - first + 1))
            {
                var end = start + (letters == 0 ? 0 : duration * word.Text.Length / letters);
                result.Add(first == last ? word : With(word, start, end));
                start = end;
            }

            first = last + 1;
        }

        return result;
    }

    private static TranscriptWord With(TranscriptWord word, double start, double end) =>
        new() { Text = word.Text, Confidence = word.Confidence, Start = Math.Round(start, 3), End = Math.Round(end, 3) };

    [GeneratedRegex(@"silence_(?<edge>start|end): (?<time>-?[0-9.]+)")]
    private static partial Regex SilenceLine();
}
