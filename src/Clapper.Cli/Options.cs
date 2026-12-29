namespace Clapper.Cli;

/// <summary>
/// A tiny options parser: positional arguments plus --key value, --key=value and --flag.
/// Hand-rolled on purpose: the CLI has no third-party dependencies.
/// </summary>
public sealed class Options
{
    private readonly Dictionary<string, string?> _values = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Positional { get; } = [];

    public string? Value(string name) => _values.TryGetValue(name, out var value) ? value : null;

    public bool Has(string name) => _values.ContainsKey(name);

    public string RequirePositional(int index, string usage) =>
        Positional.Count > index
            ? Positional[index]
            : throw new InvalidOperationException($"Usage: {usage}");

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

            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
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
