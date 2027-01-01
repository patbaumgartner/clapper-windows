using System.Text.Json;
using System.Text.Json.Serialization;

namespace PatBaumgartner.Clapper.Core.Domain;

/// <summary>Shared JSON settings for everything Clapper writes to disk.</summary>
public static class ClapperJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Compact options for JSON Lines files (one object per line, no indentation).</summary>
    public static readonly JsonSerializerOptions LineOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };
}

/// <summary>One spoken word with its timing, as produced by a transcription engine.</summary>
public sealed class TranscriptWord
{
    public double Start { get; init; }

    public double End { get; init; }

    public string Text { get; init; } = string.Empty;

    /// <summary>Engine confidence in [0,1], if provided.</summary>
    public double? Confidence { get; init; }
}

/// <summary>A sentence-level chunk of the transcript, used for display and captions.</summary>
public sealed class TranscriptSegment
{
    public double Start { get; init; }

    public double End { get; init; }

    public string Text { get; init; } = string.Empty;
}

/// <summary>A silence between two words (or before the first / after the last word).</summary>
public readonly record struct SilenceGap(double Start, double End)
{
    public double Duration => End - Start;
}

/// <summary>The full transcript of one take.</summary>
public sealed class Transcript
{
    /// <summary>BCP-47 language tag, e.g. "de-CH" or "en-US".</summary>
    public string Language { get; set; } = "en-US";

    /// <summary>True when words carry reliable timing. False for engines that only return plain text.</summary>
    public bool HasWordTimings { get; set; } = true;

    public List<TranscriptWord> Words { get; set; } = [];

    public List<TranscriptSegment> Segments { get; set; } = [];

    public static Transcript FromJson(string json) =>
        System.Text.Json.JsonSerializer.Deserialize<Transcript>(json, ClapperJson.Options)
            ?? throw new InvalidDataException("Transcript could not be parsed.");

    public string ToJson() => System.Text.Json.JsonSerializer.Serialize(this, ClapperJson.Options);

    /// <summary>Finds every silence of at least <paramref name="minDuration"/> seconds between words.</summary>
    public IReadOnlyList<SilenceGap> FindGaps(double minDuration)
    {
        var gaps = new List<SilenceGap>();
        if (Words.Count == 0)
        {
            return gaps;
        }

        for (var i = 1; i < Words.Count; i++)
        {
            var start = Words[i - 1].End;
            var end = Words[i].Start;
            if (end - start >= minDuration)
            {
                gaps.Add(new SilenceGap(start, end));
            }
        }

        return gaps;
    }

    /// <summary>The silence before the first word, if any.</summary>
    public SilenceGap? LeadingSilence(double minDuration)
    {
        if (Words.Count == 0 || Words[0].Start < minDuration)
        {
            return null;
        }

        return new SilenceGap(0, Words[0].Start);
    }

    /// <summary>The silence after the last word up to <paramref name="takeDuration"/>, if any.</summary>
    public SilenceGap? TrailingSilence(double takeDuration, double minDuration)
    {
        if (Words.Count == 0)
        {
            return null;
        }

        var start = Words[^1].End;
        return takeDuration - start >= minDuration ? new SilenceGap(start, takeDuration) : null;
    }
}
