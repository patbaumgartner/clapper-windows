using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;
using Xunit;

namespace PatBaumgartner.Clapper.Core.Tests;

public sealed class SentencesTests
{
    private const double Duration = 20;

    /// <summary>Words of 0.4 s with 0.1 s between them; "|" is a pause of two seconds.</summary>
    private static Transcript Say(string text)
    {
        var transcript = new Transcript();
        var time = 0.5;
        foreach (var word in text.Split(' '))
        {
            if (word == "|")
            {
                time += 2;
                continue;
            }

            transcript.Words.Add(new TranscriptWord { Start = Math.Round(time, 2), End = Math.Round(time + 0.4, 2), Text = word });
            time += 0.5;
        }

        return transcript;
    }

    private static IReadOnlyList<Sentence> Four => Sentences.Split(Say("One is here. Two is here. Three is here. Four is here."));

    private static string Left(IReadOnlyList<Sentence> sentences, IReadOnlyList<EditProposal> edits) =>
        string.Join(' ', sentences.SelectMany(s => s.Words).Where(w => !Sentences.IsCut(w, edits)).Select(w => w.Text));

    [Fact]
    public void Dots_that_do_not_end_a_sentence_are_known()
    {
        var german = Say("Am 3. Mai lernen wir z.B. Scrum kennen. Was ist das? Gut | und weiter");
        german.Language = "de";
        var sentences = Sentences.Split(german);

        Assert.Equal(["Am 3. Mai lernen wir z.B. Scrum kennen.", "Was ist das?", "Gut", "und weiter"], sentences.Select(s => s.Text));
        Assert.Equal([1, 2, 3, 4], sentences.Select(s => s.Number));
        Assert.Equal(["Welcome to week 3.", "Today we start."], Sentences.Split(Say("Welcome to week 3. Today we start.")).Select(s => s.Text));
    }

    [Fact]
    public void Without_word_times_the_segments_serve()
    {
        var transcript = new Transcript { HasWordTimings = false, Segments = [new() { Start = 1, End = 3, Text = " Hello there." }] };

        Assert.Equal("Hello there.", Assert.Single(Sentences.Split(transcript)).Text);
    }

    [Fact]
    public void A_cut_takes_the_whole_sentence_and_nothing_of_its_neighbors()
    {
        var change = Sentences.Cut(Four, [2], [], "take-1", Duration);

        Assert.Single(change.Saved);
        Assert.Equal("One is here. Three is here. Four is here.", Left(Four, change.Saved));
        Assert.All(Four[0].Words.Concat(Four[2].Words), w => Assert.False(w.End > change.Saved[0].Start && w.Start < change.Saved[0].End));
    }

    [Fact]
    public void Neighbors_become_one_cut_and_what_is_gone_is_not_cut_twice()
    {
        var first = Sentences.Cut(Four, [1], [], "take-1", Duration);
        var second = Sentences.Cut(Four, [4, 1, 3], first.Saved, "take-1", Duration);

        Assert.Single(second.Saved);
        Assert.Equal("Two is here.", Left(Four, [.. first.Saved, .. second.Saved]));
    }

    [Fact]
    public void A_sentence_in_the_middle_of_a_cut_comes_back_alone()
    {
        var cut = Sentences.Cut(Four, [1, 2, 3], [], "take-1", Duration).Saved;

        var change = Sentences.Restore(Four, [2], cut, "take-1", Duration);

        Assert.Equal("Two is here. Four is here.", Left(Four, change.Saved));
        Assert.Equal(2, change.Saved.Select(e => e.Id).Distinct().Count());
        Assert.Empty(change.Removed); // the first part keeps the id of the cut
    }

    [Fact]
    public void Bringing_back_everything_leaves_no_cut()
    {
        var cut = Sentences.Cut(Four, [2, 3], [], "take-1", Duration).Saved;

        var change = Sentences.Restore(Four, [2, 3], cut, "take-1", Duration);

        Assert.Empty(change.Saved);
        Assert.Equal([cut[0].Id], change.Removed);
    }

    [Fact]
    public void Something_shown_in_silence_after_a_sentence_stays()
    {
        var sentences = Sentences.Split(Say("Look at this. | | | And on."));

        var cut = Assert.Single(Sentences.Cut(sentences, [1], [], "take-1", Duration).Saved);

        Assert.True(cut.End < sentences[0].End + 0.7);
    }

    [Fact]
    public void An_unknown_number_is_an_error() =>
        Assert.Throws<InvalidOperationException>(() => Sentences.Cut(Four, [5], [], "take-1", Duration));
}
