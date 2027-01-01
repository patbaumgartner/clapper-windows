using PatBaumgartner.Clapper.Core.Domain;

namespace PatBaumgartner.Clapper.Core.Editing;

/// <summary>
/// What is only a sound in one language is a word in another: "um" is hesitation in English, but
/// "around" in German and "one" in Portuguese. So every language has its own list.
/// </summary>
internal static class SpeechHabits
{
    /// <summary>Sounds that are no word in any language Clapper knows.</summary>
    private static readonly string[] Everywhere = ["uhm", "erm", "ehm", "hm", "hmm", "hmmm", "mh", "mhm", "äh", "ähm", "öh", "öhm", "euh", "euhm"];

    private static readonly Dictionary<string, string[]> FillersByLanguage = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = ["um", "umm", "uh", "uhh", "eh", "em"],
        ["de"] = ["eh", "ehem", "em", "uh"], // not "um": "um zehn Uhr"
        ["lb"] = ["eh", "em", "uh"],
        ["nl"] = ["eh", "uh", "um"],
        ["fr"] = ["heu", "euhh", "hum"],
        ["it"] = ["eh", "uhm", "mmm"],
        ["es"] = ["eh", "em", "mmm"],
        ["pt"] = ["hã", "ahn", "hum"], // not "um" and "em": "one" and "in"
        ["sv"] = ["eh", "öhh"],
        ["da"] = ["øh", "øhm", "æh"],
        ["no"] = ["eh", "øh", "æh"],
        ["fi"] = ["ööh", "öö", "ää"],
        ["pl"] = ["yyy", "eee", "yy", "ee"],
        ["cs"] = ["ehm", "eee", "ééé"],
        ["hu"] = ["ööö", "öö", "izé"],
        ["tr"] = ["ıı", "ııı", "eee", "ee"],
        ["ru"] = ["эм", "ээ", "эээ", "э", "хм", "гм", "мм", "ммм"],
        ["uk"] = ["ем", "ее", "еее", "е", "хм", "гм"],
        ["el"] = ["εεε", "εε", "χμ"],
        ["ja"] = ["えーと", "えーっと", "えっと", "えと", "ええと", "えー", "えーー", "うーん", "んー"], // not "あの", which is also "that"
        ["zh"] = ["呃", "嗯", "额", "唔"],
        ["ko"] = ["음", "어", "으음", "엄"],
        ["hi"] = ["उम", "हम्म", "अं"],
        ["ar"] = ["اممم", "امم", "ممم"],
        ["he"] = ["אהה", "אממ", "אמ"],
    };

    /// <summary>
    /// Words that come twice in a row in a correct sentence: "die, die die Prüfung schreiben",
    /// "nous nous voyons", "that that".
    /// </summary>
    private static readonly Dictionary<string, string[]> DoublesByLanguage = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = ["that", "had", "very", "bye", "no", "yes", "so"],
        ["de"] = ["der", "die", "das", "den", "dem", "denen", "sie", "sehr", "ganz", "ja", "nein", "so", "viel"],
        ["nl"] = ["die", "dat", "heel", "ja", "nee"],
        ["fr"] = ["nous", "vous", "très", "oui", "non", "que"],
        ["it"] = ["piano", "molto", "piccolo", "così", "quasi", "sì", "no", "via", "man", "pian"],
        ["es"] = ["muy", "no", "sí", "casi"],
        ["pt"] = ["muito", "não", "sim", "quase", "logo"],
    };

    /// <summary>The fillers of the language, or those of English when nobody knows which one it is.</summary>
    public static HashSet<string> Fillers(Transcript transcript)
    {
        var language = Writing.LanguageOf(transcript);
        var own = FillersByLanguage.GetValueOrDefault(language is "" or "auto" ? "en" : language, []);
        return new HashSet<string>(Everywhere.Concat(own), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>True when saying the word twice is more likely meant than a slip.</summary>
    /// <remarks>Languages without spaces, and some with, double syllables as a matter of course: 看看, いろいろ, धीरे धीरे.</remarks>
    public static bool IsMeantTwice(Transcript transcript, string word)
    {
        var language = Writing.LanguageOf(transcript);
        return language is "hi" or "ur" or "bn" or "mr" or "ta" or "te" or "gu" or "pa" or "id" or "ms" or "tr" or "vi" or "tl" or "sw"
            || Writing.IsUnspaced(word)
            || word.All(char.IsDigit)
            || DoublesByLanguage.GetValueOrDefault(language, []).Contains(word, StringComparer.OrdinalIgnoreCase);
    }
}
