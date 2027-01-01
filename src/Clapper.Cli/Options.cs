using System.Globalization;
using System.Text.Json;

namespace PatBaumgartner.Clapper.Cli;

/// <summary>
/// A tiny options parser: positional arguments plus --key value, --key=value and --flag.
/// Hand-rolled on purpose: the CLI has no third-party dependencies.
/// </summary>
public sealed class Options
{
    /// <summary>
    /// Options that never take a value. Without this list "accept --all my-project" would swallow
    /// the project id as the value of --all.
    /// </summary>
    private static readonly HashSet<string> Flags = new(StringComparer.OrdinalIgnoreCase)
    {
        "activate", "all", "all-profiles", "all-takes", "auto-approve", "clean-voice", "mic", "no-activity", "restore",
        "system-sound", "test-pattern", "track-clicks", "vtt", "yes", "youtube",
    };

    private readonly Dictionary<string, string?> _values = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Positional { get; } = [];

    public string? Value(string name) => _values.TryGetValue(name, out var value) ? value : null;

    public bool Has(string name) => _values.ContainsKey(name);

    /// <summary>A numeric option, or null when it was not given.</summary>
    public double? Number(string name)
    {
        if (!Has(name))
        {
            return null;
        }

        return double.TryParse(Value(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number
            : throw new InvalidOperationException($"--{name} needs a number, for example --{name} 12.5");
    }

    /// <summary>A moment as seconds, m:ss or h:mm:ss, or null when it was not given.</summary>
    public double? Time(string name)
    {
        if (!Has(name))
        {
            return null;
        }

        var parts = (Value(name) ?? string.Empty).Split(':');
        var seconds = 0.0;
        foreach (var part in parts)
        {
            if (parts.Length > 3 || !double.TryParse(part, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
            {
                throw new InvalidOperationException($"--{name} needs a time, for example --{name} 90 or --{name} 1:30");
            }

            seconds = seconds * 60 + number;
        }

        return seconds;
    }

    /// <summary>An option with a fixed set of values, matched without regard to case or dashes.</summary>
    public T Choice<T>(string name, T fallback) where T : struct, Enum
    {
        if (!Has(name))
        {
            return fallback;
        }

        return Enum.TryParse<T>(Value(name)?.Replace("-", string.Empty), ignoreCase: true, out var choice) && Enum.IsDefined(choice)
            ? choice
            : throw new InvalidOperationException($"--{name} is one of: {string.Join(", ", Enum.GetNames<T>().Select(JsonNamingPolicy.CamelCase.ConvertName))}");
    }

    public string RequirePositional(int index, string usage) =>
        Positional.Count > index
            ? Positional[index]
            : throw new InvalidOperationException($"Usage: clapper {usage}");

    public static Options Parse(string[] args)
    {
        var options = new Options();

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                options.Positional.Add(arg);
                continue;
            }

            var key = arg[2..];
            var equals = key.IndexOf('=');
            if (equals >= 0)
            {
                options._values[key[..equals]] = key[(equals + 1)..];
                continue;
            }

            if (Flags.Contains(key))
            {
                options._values[key] = null;
            }
            else if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                options._values[key] = args[i + 1];
                i++;
            }
            else
            {
                options._values[key] = null;
            }
        }

        return options;
    }
}
