using System.Text.RegularExpressions;

namespace Clapper.Core.Logging;

/// <summary>
/// Masks secrets before anything is written to disk. The event log records command lines,
/// and command lines carry tokens. This masker runs on every string that enters the log,
/// so a leaked project folder never leaks an API key.
/// </summary>
public static partial class SecretMasker
{
    /// <summary>Replacement text for every masked secret.</summary>
    public const string Mask = "[redacted]";

    [GeneratedRegex(@"sk-[A-Za-z0-9_\-]{16,}", RegexOptions.ExplicitCapture)]
    private static partial Regex OpenAiStyleKey();

    [GeneratedRegex(@"ghp_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|gho_[A-Za-z0-9]{20,}|ghs_[A-Za-z0-9]{20,}", RegexOptions.ExplicitCapture)]
    private static partial Regex GitHubToken();

    [GeneratedRegex(@"glpat-[A-Za-z0-9_\-]{20,}", RegexOptions.ExplicitCapture)]
    private static partial Regex GitLabToken();

    [GeneratedRegex(@"AKIA[0-9A-Z]{16}", RegexOptions.ExplicitCapture)]
    private static partial Regex AwsAccessKey();

    [GeneratedRegex(@"xox[baprs]-[A-Za-z0-9\-]{10,}", RegexOptions.ExplicitCapture)]
    private static partial Regex SlackToken();

    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9._~+/\-]+=*", RegexOptions.ExplicitCapture | RegexOptions.IgnoreCase)]
    private static partial Regex BearerToken();

    [GeneratedRegex(@"(?<key>\b(password|passwd|pwd|secret|token|api[_-]?key|apikey|access[_-]?key|private[_-]?key)\b\s*[=:]\s*)(?<value>\S+)", RegexOptions.ExplicitCapture | RegexOptions.IgnoreCase)]
    private static partial Regex KeyValueSecret();

    [GeneratedRegex(@"(?<prefix>[A-Za-z][A-Za-z0-9+.\-]*://[^:/\s@]+:)(?<value>[^@\s]+)(?<suffix>@)", RegexOptions.ExplicitCapture)]
    private static partial Regex UrlBasicAuth();

    [GeneratedRegex(@"(?<prefix>\b(?:Password|Pwd)\s*=\s*)(?<value>[^;\s]+)(?<suffix>)", RegexOptions.ExplicitCapture | RegexOptions.IgnoreCase)]
    private static partial Regex ConnectionStringPassword();

    /// <summary>Returns <paramref name="input"/> with every recognizable secret replaced by <see cref="Mask"/>.</summary>
    public static string MaskSecrets(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return input;
        }

        var result = input;
        result = OpenAiStyleKey().Replace(result, Mask);
        result = GitHubToken().Replace(result, Mask);
        result = GitLabToken().Replace(result, Mask);
        result = AwsAccessKey().Replace(result, Mask);
        result = SlackToken().Replace(result, Mask);
        result = BearerToken().Replace(result, m => m.Value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? "Bearer " + Mask : Mask);
        result = KeyValueSecret().Replace(result, m => m.Groups["key"].Value + Mask);
        result = UrlBasicAuth().Replace(result, m => m.Groups["prefix"].Value + Mask + m.Groups["suffix"].Value);
        result = ConnectionStringPassword().Replace(result, m => m.Groups["prefix"].Value + Mask);
        return result;
    }

    /// <summary>Masks a whole event record's free-text fields in place-safe fashion (returns a new record).</summary>
    public static Domain.EventRecord MaskEvent(Domain.EventRecord record) => record with
    {
        Command = record.Command is null ? null : MaskSecrets(record.Command),
        WindowTitle = record.WindowTitle is null ? null : MaskSecrets(record.WindowTitle),
        Text = record.Text is null ? null : MaskSecrets(record.Text),
        Label = record.Label is null ? null : MaskSecrets(record.Label),
    };
}
