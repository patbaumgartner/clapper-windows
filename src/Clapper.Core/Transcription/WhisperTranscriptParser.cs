using System.Globalization;
using System.Text.Json;
using PatBaumgartner.Clapper.Core.Domain;

namespace PatBaumgartner.Clapper.Core.Transcription;

/// <summary>
/// Parses the JSON output of whisper.cpp (and compatible engines) into a Clapper <see cref="Transcript"/>.
/// With <c>-ojf</c> whisper times every token and words are assembled from those. Older output only times
/// whole segments; then the segment's time is spread across its words by length, which is a fair
/// guess but hides the pauses inside a sentence.
/// </summary>
public static class WhisperTranscriptParser
{
    /// <summary>Parses whisper.cpp JSON. Throws <see cref="InvalidDataException"/> on unexpected shapes.</summary>
    public static Transcript Parse(string json, string language = "auto")
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("transcription", out var transcription)
            && !document.RootElement.TryGetProperty("segments", out transcription))
        {
            throw new InvalidDataException("Whisper output has no 'transcription' or 'segments' array.");
        }

        var transcript = new Transcript { Language = DetectedLanguage(document.RootElement) ?? language };

        foreach (var segment in transcription.EnumerateArray())
        {
            var text = segment.TryGetProperty("text", out var textElement) ? textElement.GetString() ?? string.Empty : string.Empty;
            text = text.Trim();
            if (text.Length == 0)
            {
                continue;
            }

            var (start, end) = SegmentTimes(segment);
            transcript.Segments.Add(new TranscriptSegment { Start = start, End = end, Text = text });
            if (!TryAddTimedWords(transcript.Words, segment))
            {
                AddWordsWithSpreadTiming(transcript.Words, text, start, end);
            }
        }

        return transcript;
    }

    private static string? DetectedLanguage(JsonElement root) =>
        root.TryGetProperty("result", out var result) && result.TryGetProperty("language", out var language)
            ? language.GetString()
            : null;

    /// <summary>
    /// Joins whisper's tokens into words: a token that starts with a space starts a word, the rest
    /// ("ing", ",") continue it. Returns false when there are no usable token times.
    /// </summary>
    private static bool TryAddTimedWords(List<TranscriptWord> words, JsonElement segment)
    {
        if (!segment.TryGetProperty("tokens", out var tokens) || tokens.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var timed = new List<TranscriptWord>();
        foreach (var token in tokens.EnumerateArray())
        {
            var text = token.TryGetProperty("text", out var textElement) ? textElement.GetString() ?? string.Empty : string.Empty;
            if (text.Length == 0 || text.StartsWith("[_", StringComparison.Ordinal) || !token.TryGetProperty("offsets", out _))
            {
                continue; // "[_BEG_]" and friends are markers, not speech
            }

            if (text.Contains('\uFFFD'))
            {
                return false; // a character was split over two tokens; the segment text has it whole
            }

            var (start, end) = SegmentTimes(token);
            if (timed.Count == 0 || text.StartsWith(' '))
            {
                timed.Add(new TranscriptWord { Start = start, End = end, Text = text.Trim() });
            }
            else
            {
                var word = timed[^1];
                timed[^1] = new TranscriptWord { Start = word.Start, End = Math.Max(word.End, end), Text = word.Text + text.TrimEnd() };
            }
        }

        timed.RemoveAll(w => w.Text.Length == 0);
        words.AddRange(timed);
        return timed.Count > 0;
    }

    private static (double Start, double End) SegmentTimes(JsonElement segment)
    {
        // Preferred: numeric offsets in milliseconds (whisper.cpp -oj).
        if (segment.TryGetProperty("offsets", out var offsets)
            && offsets.TryGetProperty("from", out var from)
            && offsets.TryGetProperty("to", out var to))
        {
            return (from.GetInt64() / 1000.0, to.GetInt64() / 1000.0);
        }

        // Fallback: human-readable timestamps "00:00:01,000".
        if (segment.TryGetProperty("timestamps", out var timestamps)
            && timestamps.TryGetProperty("from", out var fromTs)
            && timestamps.TryGetProperty("to", out var toTs))
        {
            return (ParseTimestamp(fromTs.GetString()), ParseTimestamp(toTs.GetString()));
        }

        throw new InvalidDataException("Whisper segment has no offsets or timestamps.");
    }

    private static double ParseTimestamp(string? value)
    {
        if (string.IsNullOrEmpty(value) || !TimeSpan.TryParseExact(value, @"hh\:mm\:ss\,fff", CultureInfo.InvariantCulture, out var span))
        {
            throw new InvalidDataException($"Unparseable whisper timestamp '{value}'.");
        }

        return span.TotalSeconds;
    }

    /// <summary>
    /// Adds the segment's words, spreading [start, end] across them proportionally to word length.
    /// </summary>
    internal static void AddWordsWithSpreadTiming(List<TranscriptWord> words, string text, double start, double end)
    {
        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return;
        }

        var totalWeight = tokens.Sum(t => Math.Max(1, t.Trim(',', '.', '!', '?', ':', ';').Length));
        var cursor = start;
        var duration = end - start;

        foreach (var token in tokens)
        {
            var weight = Math.Max(1, token.Trim(',', '.', '!', '?', ':', ';').Length);
            var slice = duration * weight / totalWeight;
            words.Add(new TranscriptWord { Start = Math.Round(cursor, 3), End = Math.Round(cursor + slice, 3), Text = token });
            cursor += slice;
        }
    }
}
