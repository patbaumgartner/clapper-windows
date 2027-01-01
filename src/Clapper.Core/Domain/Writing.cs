using System.Globalization;
using System.Text;

namespace PatBaumgartner.Clapper.Core.Domain;

/// <summary>
/// How languages write words and sentences. Most put spaces between words; Chinese, Japanese, Thai
/// and a few others do not, and many end a sentence with something else than a full stop.
/// </summary>
public static class Writing
{
    /// <summary>Marks around a word that do not belong to it.</summary>
    public static readonly char[] Punctuation = [.. ".,;:!?…\"'“”„«»‹›()[]–—-。．，、；：！？「」『』（）【】《》〈〉・｡､؟،؛۔।॥¿¡"];

    private static readonly char[] SentenceEnds = [.. ".!?…。．！？｡؟۔।॥"];

    private static readonly char[] OpeningMarks = [.. "“「『（【《〈([¿¡"];

    private static readonly char[] ClosingMarks = [.. "\"'”“»«)」』）】》〉"];

    /// <summary>Languages that write "3." for "third", so that the dot does not end a sentence.</summary>
    private static readonly HashSet<string> LanguagesWithDottedOrdinals = new(StringComparer.OrdinalIgnoreCase)
    {
        "de", "da", "no", "nb", "nn", "fi", "et", "lv", "cs", "sk", "sl", "hr", "sr", "bs", "pl", "hu", "is", "tr", "eu", "lb",
    };

    /// <summary>"de" for "de-CH". Whisper reports two letters, other engines more.</summary>
    public static string LanguageOf(Transcript transcript) => transcript.Language.Split('-', '_')[0].ToLowerInvariant();

    public static bool HasDottedOrdinals(Transcript transcript) => LanguagesWithDottedOrdinals.Contains(LanguageOf(transcript));

    /// <summary>True for a character of a script without spaces between words.</summary>
    public static bool IsUnspaced(char c) =>
        c is (>= '\u0E00' and <= '\u0EFF')   // Thai, Lao
            or (>= '\u1000' and <= '\u109F') // Burmese
            or (>= '\u1780' and <= '\u17FF') // Khmer
            or (>= '\u3000' and <= '\u30FF') // Japanese, and Chinese punctuation
            or (>= '\u3400' and <= '\u9FFF') // Chinese characters
            or (>= '\uF900' and <= '\uFAFF')
            or (>= '\uFF00' and <= '\uFFEF') // full-width forms
            or (>= '\uD840' and <= '\uD87F'); // rare Chinese characters, as surrogates

    public static bool IsUnspaced(string text) => text.Any(IsUnspaced);

    /// <summary>Puts words together the way they are written: with a space, except where the script has none.</summary>
    public static string Join(IEnumerable<string> words)
    {
        var text = new StringBuilder();
        var before = string.Empty;
        foreach (var word in words.Select(w => w.Trim()).Where(w => w.Length > 0))
        {
            if (NeedsSpace(before, word))
            {
                text.Append(' ');
            }

            text.Append(word);
            before = word;
        }

        return text.ToString();
    }

    /// <summary>True when there is a space between two words. A comma after a Chinese character does not change that there is none.</summary>
    public static bool NeedsSpace(string before, string word) =>
        before.Length > 0 && word.Length > 0
        && !(IsUnspaced(before.TrimEnd(Punctuation) is { Length: > 0 } letters ? letters[^1] : before[^1])
            && IsUnspaced(word.TrimStart(Punctuation) is { Length: > 0 } rest ? rest[0] : word[0]));

    /// <summary>
    /// The pieces of a text that can have a time of their own: words, or single characters where there
    /// are no spaces. Punctuation stays with what is before it.
    /// </summary>
    public static List<string> Pieces(string text)
    {
        var pieces = new List<string>();
        foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!IsUnspaced(word))
            {
                pieces.Add(word);
                continue;
            }

            var isNew = true;
            var elements = StringInfo.GetTextElementEnumerator(word);
            while (elements.MoveNext())
            {
                var element = elements.GetTextElement();
                var joins = !isNew && ContinuesWord(pieces[^1], element);
                if (joins)
                {
                    pieces[^1] += element;
                }
                else
                {
                    pieces.Add(element);
                }

                isNew = false;
            }
        }

        return pieces;
    }

    /// <summary>True when the token goes on with the word before it instead of starting another one.</summary>
    public static bool ContinuesWord(string word, string next) =>
        next.Length > 0 && word.Length > 0
        && !(IsUnspaced(word[^1]) && OpeningMarks.Contains(next[0]))
        && (Punctuation.Contains(next[0]) || Punctuation.Contains(word[0]) && word.Length == 1 || (!IsUnspaced(word[^1]) && !IsUnspaced(next[0])));

    /// <summary>True when the text ends the way a sentence does, whatever quotes come after it.</summary>
    public static bool EndsSentence(string text) => text.Trim().TrimEnd(ClosingMarks) is { Length: > 0 } t && SentenceEnds.Contains(t[^1]);

    /// <summary>How wide a text is on the screen, in letters. Chinese characters are as wide as two.</summary>
    public static int Width(string text) => text.Sum(c => c >= '\u2E80' && IsUnspaced(c) || c is >= '\uAC00' and <= '\uD7A3' ? 2 : 1);
}
