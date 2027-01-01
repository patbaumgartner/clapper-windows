using System.Text;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;

namespace PatBaumgartner.Clapper.App.ViewModels;

/// <summary>Words next to each other that are all in the video, or all cut.</summary>
public sealed record SpokenRun(string Text, bool IsCut);

/// <summary>One sentence of the take in the text view.</summary>
public sealed class SentenceItem(Sentence sentence) : ObservableObject
{
    public Sentence Sentence { get; } = sentence;

    public int Number => Sentence.Number;

    public double Start => Sentence.Start;

    public string When => Format.Clock(Sentence.Start);

    private IReadOnlyList<SpokenRun> _runs = [new SpokenRun(sentence.Text, false)];
    public IReadOnlyList<SpokenRun> Runs { get => _runs; private set => Set(ref _runs, value, [nameof(IsCut), nameof(Summary)]); }

    /// <summary>True when nothing of the sentence is left in the video.</summary>
    public bool IsCut => Runs.All(r => r.IsCut);

    private bool _isCurrent;
    /// <summary>True while the playhead is in this sentence.</summary>
    public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }

    private string? _draft;
    /// <summary>The text while the user corrects it, or null.</summary>
    public string? Draft { get => _draft; set => Set(ref _draft, value, [nameof(IsCorrecting)]); }

    public bool IsCorrecting => Draft is not null;

    /// <summary>What a screen reader says for the row.</summary>
    public string Summary => $"{When}. {Sentence.Text}{(IsCut ? " Cut." : string.Empty)}";

    public void Update(IReadOnlyList<EditProposal> cuts)
    {
        var runs = new List<SpokenRun>();
        var text = new StringBuilder();
        var isCut = false;
        var last = string.Empty;
        foreach (var word in Sentence.Words)
        {
            var isWordCut = Sentences.IsCut(word, cuts);
            if (isWordCut != isCut && text.Length > 0)
            {
                runs.Add(new SpokenRun(text.ToString(), isCut));
                text.Clear();
            }

            isCut = isWordCut;
            text.Append(Writing.NeedsSpace(last, word.Text.Trim()) ? " " : string.Empty).Append(word.Text.Trim());
            last = word.Text.Trim();
        }

        runs.Add(new SpokenRun(text.ToString(), isCut));
        if (!runs.SequenceEqual(Runs))
        {
            Runs = runs;
        }
    }
}
