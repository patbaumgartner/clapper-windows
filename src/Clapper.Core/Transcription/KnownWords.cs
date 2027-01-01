using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;
using PatBaumgartner.Clapper.Core.Storage;

namespace PatBaumgartner.Clapper.Core.Transcription;

/// <summary>
/// Names and terms of a project that whisper is told before it listens. What the user corrects joins
/// them, so the next take of the same course is heard right.
/// </summary>
public static class KnownWords
{
    private const int Most = 100;

    /// <summary>Whisper takes about two hundred tokens before the sound; more would push the first ones out.</summary>
    private const int LongestPrompt = 500;

    /// <summary>Reads "Kubernetes, ArchUnit" as two words. Several words in a row stay one term.</summary>
    public static IReadOnlyList<string> Parse(string? text) =>
        (text ?? string.Empty).Split([',', ';', '\n', '\r', '、', '，'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>Adds words to those of the project. The newest are last; what is known already moves there.</summary>
    public static void Add(ProjectStore store, string projectId, IEnumerable<string> words)
    {
        var added = words.Select(w => w.Trim()).Where(w => w.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (added.Count > 0 && store.LoadProject(projectId) is { } project)
        {
            Set(store, project, [.. (project.Words ?? []).Except(added, StringComparer.Ordinal), .. added]);
        }
    }

    public static void Set(ProjectStore store, Project project, IReadOnlyList<string> words)
    {
        List<string>? kept = words.Count == 0 ? null : [.. words.TakeLast(Most)];
        if (!(project.Words ?? []).SequenceEqual(kept ?? []))
        {
            project.Words = kept;
            store.SaveProject(project);
        }
    }

    /// <summary>
    /// Remembers what a correction was about when it looks like a name or a term: with a capital letter or a
    /// digit, or in a script that has neither. "the" for "a" teaches nothing.
    /// </summary>
    public static void Learn(ProjectStore store, string projectId, Misheard? misheard)
    {
        if (misheard is { Right: var right } && (right.Any(c => char.IsUpper(c) || char.IsDigit(c)) || Writing.IsUnspaced(right)))
        {
            Add(store, projectId, [right]);
        }
    }

    /// <summary>What whisper reads before it listens, or null. Ends like a sentence, because whisper goes on in the style it is given.</summary>
    internal static string? Prompt(Project project)
    {
        var words = new List<string>();
        var length = 0;
        foreach (var word in (project.Words ?? []).AsEnumerable().Reverse())
        {
            length += Writing.Width(word) + 2;
            if (length > LongestPrompt)
            {
                break;
            }

            words.Insert(0, word);
        }

        return words.Count == 0 ? null : string.Join(", ", words) + ".";
    }
}
