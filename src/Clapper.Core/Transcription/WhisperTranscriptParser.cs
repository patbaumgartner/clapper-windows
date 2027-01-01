using System.Globalization;
using System.Text;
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
    /// <summary>
    /// Parses the file whisper.cpp wrote. Its tokens are bytes, and a Chinese character or an emoji can
    /// be spread over two of them, which is not valid text. So the file is read byte by byte and becomes
    /// text only when the bytes of a word are together again.
    /// </summary>
    public static Transcript ParseFile(string path, string language = "auto") =>
        Parse(File.ReadAllText(path, Encoding.Latin1), language, bytes => Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(bytes)));

    /// <summary>Parses whisper.cpp JSON. Throws <see cref="InvalidDataException"/> on unexpected shapes.</summary>
    public static Transcript Parse(string json, string language = "auto") => Parse(json, language, text => text);

    private static Transcript Parse(string json, string language, Func<string, string> decode)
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
            text = decode(text).Trim();
            if (text.Length == 0)
            {
                continue;
            }

            var (start, end) = SegmentTimes(segment);
            transcript.Segments.Add(new TranscriptSegment { Start = start, End = end, Text = text });
            if (!TryAddTimedWords(transcript.Words, segment, decode))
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
    /// ("ing", ",") continue it. Where the script has no spaces, every token is a word. Returns false
    /// when there are no usable token times.
    /// </summary>
    private static bool TryAddTimedWords(List<TranscriptWord> words, JsonElement segment, Func<string, string> decode)
    {
        if (!segment.TryGetProperty("tokens", out var tokens) || tokens.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var timed = new List<TranscriptWord>();
        var unfinished = string.Empty;
        var unfinishedSince = 0.0;
        foreach (var token in tokens.EnumerateArray())
        {
            var raw = token.TryGetProperty("text", out var textElement) ? textElement.GetString() ?? string.Empty : string.Empty;
            if (raw.Length == 0 || raw.StartsWith("[_", StringComparison.Ordinal) || !token.TryGetProperty("offsets", out _))
            {
                continue; // "[_BEG_]" and friends are markers, not speech
            }

            var (start, end) = SegmentTimes(token);
            if (unfinished.Length > 0)
            {
                start = unfinishedSince;
            }

            var text = decode(unfinished + raw);
            if (text.Contains('\uFFFD'))
            {
                (unfinished, unfinishedSince) = (unfinished + raw, start); // half a character; the next token has the rest
                continue;
            }

            unfinished = string.Empty;
            if (timed.Count == 0 || text.StartsWith(' ') || !Writing.ContinuesWord(timed[^1].Text, text))
            {
                timed.Add(new TranscriptWord { Start = start, End = end, Text = text.Trim() });
            }
            else
            {
                var word = timed[^1];
                timed[^1] = new TranscriptWord { Start = word.Start, End = Math.Max(word.End, end), Text = word.Text + text.TrimEnd() };
            }
        }

        if (unfinished.Length > 0)
        {
            return false; // a character that never got whole; the segment text has it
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
        var tokens = Writing.Pieces(text);
        if (tokens.Count == 0)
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
