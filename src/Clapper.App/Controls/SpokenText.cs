using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using PatBaumgartner.Clapper.App.ViewModels;

namespace PatBaumgartner.Clapper.App.Controls;

/// <summary>A sentence in which the words that are not in the video are struck out.</summary>
public sealed class SpokenText : TextBlock
{
    public static readonly DependencyProperty RunsProperty = DependencyProperty.Register(
        nameof(Runs), typeof(IReadOnlyList<SpokenRun>), typeof(SpokenText),
        new PropertyMetadata(null, (owner, _) => ((SpokenText)owner).Fill()));

    /// <summary>A derived class does not pick up the implicit style of its base, and with it the color of the theme.</summary>
    public SpokenText() => SetResourceReference(ForegroundProperty, "Text");

    public IReadOnlyList<SpokenRun>? Runs
    {
        get => (IReadOnlyList<SpokenRun>?)GetValue(RunsProperty);
        set => SetValue(RunsProperty, value);
    }

    private void Fill()
    {
        Inlines.Clear();
        foreach (var part in Runs ?? [])
        {
            var run = new Run(part.Text);
            if (part.IsCut)
            {
                run.TextDecorations = System.Windows.TextDecorations.Strikethrough;
                run.SetResourceReference(TextElement.ForegroundProperty, "Secondary");
            }

            Inlines.Add(run);
        }
    }
}
