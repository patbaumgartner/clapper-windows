using System.Text.RegularExpressions;

namespace PatBaumgartner.Clapper.Core.Logging;

/// <summary>
/// Masks secrets before anything is written to disk. The event log records command lines,
/// and command lines carry tokens. This masker runs on every string that enters the log,
/// so a leaked project folder never leaks an API key.
///
/// When in doubt it masks: a redacted word in a log line costs nothing, a leaked token does.
/// The shell hooks in <c>tools/shell</c> mirror these rules; change both together.
/// </summary>
public static partial class SecretMasker
{
    /// <summary>Replacement text for every masked secret.</summary>
    public const string Mask = "[redacted]";

    /// <summary>Names that announce a secret, with any prefix or suffix (GITHUB_TOKEN, SECRET_KEY_BASE).</summary>
    private const string SecretName =
        @"[A-Za-z0-9_.\-]*(password|passwd|passphrase|pwd|secret|token|credential|api[_-]?key|access[_-]?key|account[_-]?key|private[_-]?key)s?(_[A-Za-z0-9_]+)?";

    /// <summary>A value: a whole quoted string (spaces included), or everything up to a space or semicolon.</summary>
    private const string SecretValue = @"(""([^""\\]|\\.)*""|'[^']*'|[^\s;]+)";

    /// <summary>Tokens that are recognizable on their own, whatever surrounds them.</summary>
    [GeneratedRegex(
        @"sk-[A-Za-z0-9_\-]{16,}" +                                       // OpenAI, Anthropic
        @"|(sk|rk)_(live|test)_[A-Za-z0-9]{16,}" +                        // Stripe
        @"|gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}" +     // GitHub
        @"|glpat-[A-Za-z0-9_\-]{20,}" +                                   // GitLab
        @"|(AKIA|ASIA)[0-9A-Z]{16}" +                                     // AWS
        @"|AIza[0-9A-Za-z_\-]{35}" +                                      // Google
        @"|npm_[A-Za-z0-9]{30,}|hf_[A-Za-z0-9]{30,}" +                    // npm, Hugging Face
        @"|xox[abeoprs]-[A-Za-z0-9\-]{10,}|xapp-[A-Za-z0-9\-]{10,}" +     // Slack
        @"|eyJ[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]*" +  // JWT
        @"|-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?(-----END [A-Z ]*PRIVATE KEY-----|$)",
        RegexOptions.ExplicitCapture)]
    private static partial Regex KnownToken();

    [GeneratedRegex(@"\b(?<scheme>Bearer|Basic)\s+[A-Za-z0-9._~+/\-]{8,}=*", RegexOptions.ExplicitCapture | RegexOptions.IgnoreCase)]
    private static partial Regex AuthorizationHeader();

    [GeneratedRegex(@"(?<key>" + SecretName + @"[""']?\s*[=:]\s*)(?!Bearer\b|Basic\b)" + SecretValue, RegexOptions.ExplicitCapture | RegexOptions.IgnoreCase)]
    private static partial Regex KeyValueSecret();

    [GeneratedRegex(@"(?<key>(^|\s)--?" + SecretName + @"\s+)(?!-)" + SecretValue, RegexOptions.ExplicitCapture | RegexOptions.IgnoreCase)]
    private static partial Regex FlagSecret();

    [GeneratedRegex(@"(?<key>(^|\s)(-u|--user)[\s=]*[""']?[^:\s""']+:)(""[^""]*""|'[^']*'|[^\s""']+)", RegexOptions.ExplicitCapture)]
    private static partial Regex CurlUserPassword();

    [GeneratedRegex(@"(?<prefix>[A-Za-z][A-Za-z0-9+.\-]*://[^:/\s@]*:)[^@\s]+(@[^@\s/]+)*@", RegexOptions.ExplicitCapture)]
    private static partial Regex UrlBasicAuth();

    [GeneratedRegex(@"(?<key>[?&](sig|signature|X-Amz-Signature|key|code)=)[^&\s""']+", RegexOptions.ExplicitCapture | RegexOptions.IgnoreCase)]
    private static partial Regex SignedUrlParameter();

    /// <summary>Returns <paramref name="input"/> with every recognizable secret replaced by <see cref="Mask"/>.</summary>
    public static string MaskSecrets(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return input;
        }

        var result = KnownToken().Replace(input, Mask);
        result = AuthorizationHeader().Replace(result, "${scheme} " + Mask);
        result = UrlBasicAuth().Replace(result, "${prefix}" + Mask + "@");
        result = SignedUrlParameter().Replace(result, "${key}" + Mask);
        result = KeyValueSecret().Replace(result, "${key}" + Mask);
        result = FlagSecret().Replace(result, "${key}" + Mask);
        return CurlUserPassword().Replace(result, "${key}" + Mask);
    }

    /// <summary>Masks a whole event record's free-text fields in place-safe fashion (returns a new record).</summary>
    public static Domain.EventRecord MaskEvent(Domain.EventRecord record) => record with
    {
        Command = MaskOrNull(record.Command),
        WindowTitle = MaskOrNull(record.WindowTitle),
        File = MaskOrNull(record.File),
        Text = MaskOrNull(record.Text),
        Label = MaskOrNull(record.Label),
    };

    private static string? MaskOrNull(string? text) => text is null ? null : MaskSecrets(text);
}
