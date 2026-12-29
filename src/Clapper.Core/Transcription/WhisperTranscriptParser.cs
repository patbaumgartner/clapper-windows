using System.Globalization;
using System.Text.Json;
using Clapper.Core.Domain;

namespace Clapper.Core.Transcription;

/// <summary>
/// Parses the JSON output of whisper.cpp (and compatible engines) into a Clapper <see cref="Transcript"/>.
/// Whisper reports segment-level timings; word timings are derived by spreading each segment's time
/// across its words proportionally to word length. That approximation is good enough for pause and
/// filler detection, and it keeps Clapper's transcription fully local: no cloud, no upload.
/// </summary>
public static class WhisperTranscriptParser
{
    /// <summary>Parses whisper.cpp JSON. Throws <see cref="InvalidDataException"/> on unexpected shapes.</summary>
    public static Transcript Parse(string json, string language = "en-US")
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("transcription", out var transcription)
            && !document.RootElement.TryGetProperty("segments", out transcription))
        {
            throw new InvalidDataException("Whisper output has no 'transcription' or 'segments' array.");
        }

        var transcript = new Transcript { Language = language };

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
            AddWordsWithSpreadTiming(transcript.Words, text, start, end);
        }

        return transcript;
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
