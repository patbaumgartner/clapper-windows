using System.Globalization;
using PatBaumgartner.Clapper.Core.Domain;

namespace PatBaumgartner.Clapper.Core.Editing;

/// <summary>One sentence of a take, numbered from 1 the way people count.</summary>
public sealed record Sentence(int Number, double Start, double End, IReadOnlyList<TranscriptWord> Words)
{
    public string Text { get; } = string.Join(' ', Words.Select(w => w.Text.Trim()));
}

/// <summary>
/// Editing by text: the transcript as sentences, and cutting or bringing back whole ones. All pure
/// functions; the app and the command line apply what comes out.
/// </summary>
public static class Sentences
{
    /// <summary>A pause this long ends a sentence even without a full stop.</summary>
    private const double PauseThatEnds = 1.5;

    /// <summary>Speech without punctuation still has to come in pieces one can pick.</summary>
    private const int MostWords = 60;

    /// <summary>Air left before the next sentence, so its first sound is not clipped.</summary>
    private const double Lead = 0.1;

    /// <summary>
    /// How much of the silence after a sentence goes with it. Longer silence is often something shown
    /// on the screen, and nobody asked to cut that.
    /// </summary>
    private const double MostSilence = 0.6;

    /// <summary>Anything shorter that is left of a cut would only be a click in the sound.</summary>
    private const double ShortestCut = 0.1;

    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "z.b.", "d.h.", "u.a.", "bzw.", "ca.", "usw.", "etc.", "evtl.", "ggf.", "inkl.", "nr.", "vgl.", "dr.", "prof.",
        "e.g.", "i.e.", "vs.", "mr.", "mrs.", "ms.", "st.", "fig.", "approx.",
    };

    public static IReadOnlyList<Sentence> Split(Transcript transcript)
    {
        var words = transcript.Words.Where(w => !string.IsNullOrWhiteSpace(w.Text)).OrderBy(w => w.Start).ToList();
        if (words.Count == 0 || !transcript.HasWordTimings)
        {
            return transcript.Segments
                .Where(s => !string.IsNullOrWhiteSpace(s.Text))
                .Select((s, i) => new Sentence(i + 1, s.Start, s.End, [new TranscriptWord { Start = s.Start, End = s.End, Text = s.Text.Trim() }]))
                .ToList();
        }

        // "am 3. Mai" in German, but "See you in week 3. Bye." in English.
        var hasOrdinals = transcript.Language.StartsWith("de", StringComparison.OrdinalIgnoreCase);
        var sentences = new List<Sentence>();
        var first = 0;
        for (var i = 0; i < words.Count; i++)
        {
            if (i == words.Count - 1 || Ends(words[i], words[i + 1], hasOrdinals) || i - first + 1 >= MostWords)
            {
                sentences.Add(new Sentence(sentences.Count + 1, words[first].Start, words[i].End, words.GetRange(first, i - first + 1)));
                first = i + 1;
            }
        }

        return sentences;
    }

    private static bool Ends(TranscriptWord word, TranscriptWord next, bool hasOrdinals)
    {
        if (next.Start - word.End >= PauseThatEnds)
        {
            return true;
        }

        var text = word.Text.Trim().TrimEnd('"', '\'', '”', '“', '»', '«', ')');
        if (text.EndsWith('!') || text.EndsWith('?') || text.EndsWith('…'))
        {
            return true;
        }

        if (!text.EndsWith('.') || Abbreviations.Contains(text.TrimStart('(')))
        {
            return false;
        }

        return !text[..^1].All(char.IsDigit) || !(hasOrdinals || char.IsLower(next.Text.Trim().FirstOrDefault()));
    }

    /// <summary>
    /// What to cut so that a run of sentences is gone and the speech around it keeps its rhythm: the
    /// pause before the run stays, the one after it goes.
    /// </summary>
    internal static (double Start, double End) CutRange(IReadOnlyList<Sentence> sentences, int first, int last, double duration)
    {
        var before = first > 0 ? sentences[first - 1].End : 0;
        var start = Math.Max((before + sentences[first].Start) / 2, sentences[first].Start - Lead);
        var end = sentences[last].End + MostSilence;
        if (last + 1 < sentences.Count)
        {
            var next = sentences[last + 1].Start;
            end = Math.Min(end, Math.Max((sentences[last].End + next) / 2, next - Lead));
        }

        return (Math.Max(0, start), Math.Min(duration, end));
    }

    /// <summary>Reads "3,7-9" as 3, 7, 8, 9.</summary>
    public static IReadOnlyList<int> ParseNumbers(string? text)
    {
        var numbers = new List<int>();
        foreach (var part in (text ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var ends = part.Split('-');
            if (ends.Length > 2
                || !int.TryParse(ends[0], NumberStyles.None, CultureInfo.InvariantCulture, out var first)
                || !int.TryParse(ends[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var last)
                || last < first || last - first > 100_000)
            {
                throw new InvalidOperationException($"'{part}' is not a sentence number. Use numbers and ranges, for example 3,7-9");
            }

            numbers.AddRange(Enumerable.Range(first, last - first + 1));
        }

        return numbers.Count > 0 ? numbers : throw new InvalidOperationException("Name at least one sentence, for example 3,7-9");
    }

    /// <summary>True when nothing of the word is left in the video.</summary>
    public static bool IsCut(TranscriptWord word, IEnumerable<EditProposal> edits)
    {
        var middle = (word.Start + word.End) / 2;
        return edits.Any(e => e is { Kind: EditKind.Cut, Status: EditStatus.Accepted } && middle >= e.Start && middle < e.End);
    }

    /// <summary>Cuts these sentences. Neighbors become one cut; what is gone already stays as it is.</summary>
    public static EditChange Cut(
        IReadOnlyList<Sentence> sentences, IEnumerable<int> numbers, IReadOnlyList<EditProposal> edits, string takeId, double duration)
    {
        var chosen = Pick(sentences, numbers)
            .Where(i => !sentences[i].Words.All(w => IsCut(w, edits.Where(e => e.TakeId == takeId))))
            .ToList();
        var saved = new List<EditProposal>();
        for (var i = 0; i < chosen.Count;)
        {
            var last = i;
            while (last + 1 < chosen.Count && chosen[last + 1] == chosen[last] + 1)
            {
                last++;
            }

            var (start, end) = CutRange(sentences, chosen[i], chosen[last], duration);
            saved.Add(EditChange.ByUser(takeId, EditKind.Cut, start, end, Describe(sentences, chosen[i], chosen[last])));
            i = last + 1;
        }

        return new EditChange(saved, []);
    }

    /// <summary>
    /// Brings these sentences back, whoever cut them: every cut lets go of their time, and is split
    /// when it reached further on both sides.
    /// </summary>
    public static EditChange Restore(
        IReadOnlyList<Sentence> sentences, IEnumerable<int> numbers, IReadOnlyList<EditProposal> edits, string takeId, double duration)
    {
        var before = edits
            .Where(e => e.TakeId == takeId && e is { Kind: EditKind.Cut, Status: EditStatus.Accepted })
            .ToList();
        var cuts = before.ToList();
        foreach (var i in Pick(sentences, numbers))
        {
            var (from, to) = CutRange(sentences, i, i, duration);
            cuts = cuts.SelectMany(cut => WithoutRange(cut, from, to)).ToList();
        }

        var kept = cuts.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        return new EditChange(
            cuts.Except(before).ToList(),
            before.Where(b => !kept.Contains(b.Id)).Select(b => b.Id).ToList());
    }

    private static IEnumerable<EditProposal> WithoutRange(EditProposal cut, double from, double to)
    {
        if (to <= cut.Start || from >= cut.End)
        {
            return [cut];
        }

        var left = cut with { End = Math.Round(from, 2) };
        var right = cut with { Start = Math.Round(to, 2) };
        var hasLeft = left.End - left.Start >= ShortestCut;
        var hasRight = right.End - right.Start >= ShortestCut;
        return (hasLeft, hasRight) switch
        {
            (true, true) => [left, right with { Id = $"user-{Guid.NewGuid().ToString("N")[..12]}", ProposedBy = "user" }],
            (true, false) => [left],
            (false, true) => [right],
            _ => [],
        };
    }

    private static List<int> Pick(IReadOnlyList<Sentence> sentences, IEnumerable<int> numbers) =>
        numbers.Distinct().Order()
            .Select(n => n >= 1 && n <= sentences.Count
                ? n - 1
                : throw new InvalidOperationException($"There is no sentence {n}. This take has {sentences.Count}."))
            .ToList();

    private static string Describe(IReadOnlyList<Sentence> sentences, int first, int last)
    {
        const int longest = 60;
        var text = sentences[first].Text;
        text = text.Length > longest ? text[..longest].TrimEnd() + "…" : text;
        return first == last ? $"“{text}”" : $"{last - first + 1} sentences from “{text}”";
    }
}
