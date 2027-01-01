using System.Text.RegularExpressions;
using PatBaumgartner.Clapper.Core.Domain;

namespace PatBaumgartner.Clapper.Core.Editing;

/// <summary>A word, or a few, that were heard wrong, and what was really said.</summary>
public sealed record Misheard(string Wrong, string Right);

/// <summary>
/// Puts right what whisper misheard. Only the text changes: every word keeps the time at which it was
/// spoken, so cuts stay where they are and captions stay in step. All pure functions.
/// </summary>
public static class Corrections
{
    /// <summary>Gives one sentence of <see cref="Sentences.Split"/> a new text.</summary>
    public static Transcript Sentence(Transcript transcript, int number, string text)
    {
        var sentences = Sentences.Split(transcript);
        if (number < 1 || number > sentences.Count)
        {
            throw new InvalidOperationException($"There is no sentence {number}. This take has {sentences.Count}.");
        }

        var spoken = Words(text);
        if (spoken.Count == 0)
        {
            throw new InvalidOperationException("A sentence needs words. To take it out of the video, cut it.");
        }

        if (!HasWords(transcript))
        {
            var segments = transcript.Segments.Where(s => !string.IsNullOrWhiteSpace(s.Text)).ToList();
            segments[number - 1] = new TranscriptSegment { Start = segments[number - 1].Start, End = segments[number - 1].End, Text = Writing.Join(spoken) };
            return With(transcript, transcript.Words, segments);
        }

        var words = Ordered(transcript);
        var first = sentences.Take(number - 1).Sum(s => s.Words.Count);
        var count = sentences[number - 1].Words.Count;
        var corrected = Retell(InPieces(words.GetRange(first, count)), spoken);
        words.RemoveRange(first, count);
        words.InsertRange(first, corrected);
        return WithWords(transcript, words);
    }

    /// <summary>
    /// Replaces a word, or a few in a row, wherever they were said. Upper and lower case and the
    /// punctuation around them do not matter, and the punctuation stays.
    /// </summary>
    public static (Transcript Transcript, int Count) Everywhere(Transcript transcript, Misheard misheard)
    {
        var wrong = Words(misheard.Wrong).Select(Key).Where(k => k.Length > 0).ToList();
        var right = Words(misheard.Right);
        if (wrong.Count == 0 || right.Count == 0)
        {
            throw new InvalidOperationException("Name the word that is wrong and the one that is right.");
        }

        var count = 0;
        if (!HasWords(transcript))
        {
            var (before, after) = wrong.Any(Writing.IsUnspaced) ? (string.Empty, string.Empty) : (@"(?<!\w)", @"(?!\w)");
            var pattern = $@"{before}{string.Join(wrong.Any(Writing.IsUnspaced) ? @"\W*" : @"\W+", Words(misheard.Wrong).Select(w => Regex.Escape(w.Trim(Writing.Punctuation))))}{after}";
            var replacement = Writing.Join(right);
            var segments = transcript.Segments.Select(s => new TranscriptSegment
            {
                Start = s.Start,
                End = s.End,
                Text = Regex.Replace(s.Text, pattern, match =>
                {
                    count += match.Value == replacement ? 0 : 1;
                    return replacement;
                }, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)),
            }).ToList();
            return (count == 0 ? transcript : With(transcript, transcript.Words, segments), count);
        }

        var words = wrong.Any(Writing.IsUnspaced) ? InPieces(Ordered(transcript)) : Ordered(transcript);
        var result = new List<TranscriptWord>();
        for (var i = 0; i < words.Count;)
        {
            if (i + wrong.Count > words.Count || !Enumerable.Range(0, wrong.Count).All(n => Key(words[i + n].Text) == wrong[n]))
            {
                result.Add(words[i++]);
                continue;
            }

            var heard = words.GetRange(i, wrong.Count);
            i += wrong.Count;
            var texts = right.ToList();
            texts[0] = Before(heard[0].Text) + texts[0];
            texts[^1] += After(heard[^1].Text);
            if (texts.SequenceEqual(heard.Select(w => w.Text.Trim())))
            {
                result.AddRange(heard);
                continue;
            }

            count++;
            result.AddRange(Share(heard, texts));
        }

        return (count == 0 ? transcript : WithWords(transcript, result), count);
    }

    /// <summary>
    /// What a correction was about, when it was about one thing. It lets the app offer to put the same
    /// mistake right everywhere. Null when more changed, or only the punctuation.
    /// </summary>
    public static Misheard? Find(string before, string after)
    {
        var (old, now) = (Words(before), Words(after));
        var changes = Compare(old, now).Where(c => c.OldCount != 1 || c.NewCount != 1 || old[c.Old].Trim(Writing.Punctuation) != now[c.New].Trim(Writing.Punctuation)).ToList();
        if (changes is not [{ OldCount: > 0, NewCount: > 0 } change])
        {
            return null;
        }

        // More than a few words are a rewritten sentence, not a name that was misheard.
        var mostWords = Writing.IsUnspaced(before) ? 8 : 3;
        var wrong = Writing.Join(old.GetRange(change.Old, change.OldCount)).Trim(Writing.Punctuation);
        var right = Writing.Join(now.GetRange(change.New, change.NewCount)).Trim(Writing.Punctuation);
        return change.OldCount <= mostWords && change.NewCount <= mostWords && wrong.Length > 0 && right.Length > 0 ? new Misheard(wrong, right) : null;
    }

    private static List<string> Words(string text) => Writing.Pieces(text);

    private static string Key(string word) => word.Trim().Trim(Writing.Punctuation).ToUpperInvariant();

    private static string Before(string word) => word.Trim() is var w ? w[..^w.TrimStart(Writing.Punctuation).Length] : string.Empty;

    private static string After(string word) => word.Trim() is var w ? w[w.TrimEnd(Writing.Punctuation).Length..] : string.Empty;

    private static bool HasWords(Transcript transcript) =>
        transcript.HasWordTimings && transcript.Words.Any(w => !string.IsNullOrWhiteSpace(w.Text));

    private static List<TranscriptWord> Ordered(Transcript transcript) =>
        [.. transcript.Words.Where(w => !string.IsNullOrWhiteSpace(w.Text)).OrderBy(w => w.Start)];

    /// <summary>Without spaces whisper's words are arbitrary; single characters can be compared with what was typed.</summary>
    private static List<TranscriptWord> InPieces(List<TranscriptWord> words) =>
        [.. words.SelectMany(w => Words(w.Text) is { Count: > 1 } pieces ? Share([w], pieces) : [w])];

    /// <summary>The new words with the times of the old ones.</summary>
    private static List<TranscriptWord> Retell(List<TranscriptWord> heard, List<string> spoken)
    {
        var result = new List<TranscriptWord>();
        var at = 0;
        foreach (var change in Compare([.. heard.Select(w => w.Text.Trim())], spoken))
        {
            if (change.Old < at)
            {
                continue; // the first word, already told together with what was missing before it
            }

            result.AddRange(heard.GetRange(at, change.Old - at));
            at = change.Old + change.OldCount;
            var texts = spoken.GetRange(change.New, change.NewCount);
            if (change.OldCount > 0)
            {
                result.AddRange(Share(heard.GetRange(change.Old, change.OldCount), texts));
            }
            else if (result.Count > 0)
            {
                // A word whisper left out was spoken while it still heard the one before.
                var neighbor = result[^1];
                result.RemoveAt(result.Count - 1);
                result.AddRange(Share([neighbor], [neighbor.Text, .. texts]));
            }
            else
            {
                result.AddRange(Share([heard[0]], [.. texts, spoken[texts.Count]]));
                at = 1;
            }
        }

        result.AddRange(heard.GetRange(at, heard.Count - at));
        return result;
    }

    /// <summary>Word for word when the count is the same; otherwise the longer word gets more of the time.</summary>
    private static List<TranscriptWord> Share(List<TranscriptWord> heard, List<string> texts)
    {
        if (texts.Count == heard.Count)
        {
            return [.. heard.Zip(texts, (w, text) => w.Text.Trim() == text ? w : new TranscriptWord { Start = w.Start, End = w.End, Text = text })];
        }

        var (start, length) = (heard[0].Start, heard[^1].End - heard[0].Start);
        double letters = texts.Sum(t => t.Length);
        var words = new List<TranscriptWord>();
        var before = 0;
        foreach (var text in texts)
        {
            words.Add(new TranscriptWord
            {
                Start = Math.Round(start + length * before / letters, 3),
                End = Math.Round(start + length * (before + text.Length) / letters, 3),
                Text = text,
            });
            before += text.Length;
        }

        return words;
    }

    private readonly record struct Change(int Old, int OldCount, int New, int NewCount);

    /// <summary>
    /// The stretches that differ, in order. Words that only changed their case or punctuation are a
    /// stretch of their own, so they keep their exact time.
    /// </summary>
    private static List<Change> Compare(List<string> old, List<string> now)
    {
        // Longest common subsequence, from the end, so that it can be walked from the start.
        var common = new int[old.Count + 1, now.Count + 1];
        for (var i = old.Count - 1; i >= 0; i--)
        {
            for (var j = now.Count - 1; j >= 0; j--)
            {
                common[i, j] = Key(old[i]) == Key(now[j]) ? common[i + 1, j + 1] + 1 : Math.Max(common[i + 1, j], common[i, j + 1]);
            }
        }

        var changes = new List<Change>();
        var (o, n) = (0, 0);
        while (o < old.Count || n < now.Count)
        {
            var (fromOld, fromNew) = (o, n);
            while ((o < old.Count || n < now.Count) && !(o < old.Count && n < now.Count && Key(old[o]) == Key(now[n])))
            {
                if (n >= now.Count || (o < old.Count && common[o + 1, n] >= common[o, n + 1]))
                {
                    o++;
                }
                else
                {
                    n++;
                }
            }

            if (o > fromOld || n > fromNew)
            {
                changes.Add(new Change(fromOld, o - fromOld, fromNew, n - fromNew));
            }

            if (o < old.Count && n < now.Count)
            {
                if (old[o] != now[n])
                {
                    changes.Add(new Change(o, 1, n, 1));
                }

                o++;
                n++;
            }
        }

        return changes;
    }

    /// <summary>Segments repeat what the words say; the ones that were touched say it anew.</summary>
    private static Transcript WithWords(Transcript transcript, List<TranscriptWord> words)
    {
        var known = transcript.Words.ToHashSet<TranscriptWord>(ReferenceEqualityComparer.Instance);
        var kept = words.ToHashSet<TranscriptWord>(ReferenceEqualityComparer.Instance);
        var touched = words.Where(w => !known.Contains(w)).Concat(transcript.Words.Where(w => !kept.Contains(w))).Select(Middle).ToList();
        return With(transcript, words, [.. transcript.Segments.Select(s => !touched.Any(t => t >= s.Start && t < s.End)
            ? s
            : new TranscriptSegment { Start = s.Start, End = s.End, Text = Writing.Join(words.Where(w => Middle(w) >= s.Start && Middle(w) < s.End).Select(w => w.Text)) })]);
    }

    private static double Middle(TranscriptWord word) => (word.Start + word.End) / 2;

    private static Transcript With(Transcript transcript, List<TranscriptWord> words, List<TranscriptSegment> segments) => new()
    {
        Language = transcript.Language,
        HasWordTimings = transcript.HasWordTimings,
        Words = words,
        Segments = segments,
    };
}
