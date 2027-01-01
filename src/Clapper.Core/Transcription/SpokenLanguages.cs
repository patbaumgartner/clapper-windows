using System.Globalization;

namespace PatBaumgartner.Clapper.Core.Transcription;

/// <summary>A language whisper can write down.</summary>
public sealed record SpokenLanguage(string Code, string Name)
{
    /// <summary>What a list shows.</summary>
    public override string ToString() => Name;
}

/// <summary>The languages of the multilingual whisper models.</summary>
public static class SpokenLanguages
{
    /// <summary>Whisper listens to the first half minute and decides.</summary>
    public const string Detect = "auto";

    private static readonly HashSet<string> Codes =
    [
        .. ("en zh de es ru ko fr ja pt tr pl ca nl ar sv it id hi fi vi he uk el ms cs ro da hu ta no th ur hr bg lt la mi ml cy sk te fa lv bn "
            + "sr az sl kn et mk br eu is hy ne mn bs kk sq sw gl mr pa si km sn yo so af oc ka be tg sd gu am yi lo uz fo ht ps tk nn mt sa lb my "
            + "bo tl mg as tt haw ln ha ba jw su yue").Split(' '),
    ];

    /// <summary>What others call the same language.</summary>
    private static readonly Dictionary<string, string> Aliases = new()
    {
        ["nb"] = "no", ["iw"] = "he", ["in"] = "id", ["jv"] = "jw", ["cmn"] = "zh", ["fil"] = "tl", ["gsw"] = "de",
    };

    /// <summary>Every language under its own name, in the order of the alphabet.</summary>
    public static IReadOnlyList<SpokenLanguage> All { get; } =
        [.. Codes.Select(code => new SpokenLanguage(code, NameOf(code))).OrderBy(l => l.Name, StringComparer.InvariantCultureIgnoreCase)];

    /// <summary>"Deutsch" for "de" and "de-CH".</summary>
    public static string NameOf(string code)
    {
        var language = code.Split('-', '_')[0].ToLowerInvariant();
        try
        {
            var name = new CultureInfo(language == "jw" ? "jv" : language).NativeName;
            return name.Length == 0 ? language : char.ToUpper(name[0], CultureInfo.InvariantCulture) + name[1..];
        }
        catch (CultureNotFoundException)
        {
            return language;
        }
    }

    /// <summary>The code whisper knows: "de-CH" is "de". Anything it does not know is an error here, not a page of whisper's help.</summary>
    public static string ToWhisper(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return Detect;
        }

        var code = language.Trim().Split('-', '_')[0].ToLowerInvariant();
        code = Aliases.GetValueOrDefault(code, code);
        if (code == Detect || Codes.Contains(code))
        {
            return code;
        }

        // "German" and "Deutsch" are clear enough.
        return All.FirstOrDefault(l => string.Equals(l.Name, language.Trim(), StringComparison.OrdinalIgnoreCase)
                || string.Equals(EnglishName(l.Code), language.Trim(), StringComparison.OrdinalIgnoreCase))?.Code
            ?? throw new InvalidOperationException($"'{language}' is not a language whisper knows. Use a code such as de, fr or ja, or leave it out to detect it.");
    }

    private static string? EnglishName(string code)
    {
        try
        {
            return new CultureInfo(code).EnglishName;
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }
}
