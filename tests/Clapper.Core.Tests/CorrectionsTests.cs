using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;
using Xunit;

namespace PatBaumgartner.Clapper.Core.Tests;

public sealed class CorrectionsTests
{
    /// <summary>One word a second, 0.8 s long.</summary>
    private static Transcript Say(string text)
    {
        var words = text.Split(' ').Select((w, i) => new TranscriptWord { Start = i, End = i + 0.8, Text = w, Confidence = 0.9 }).ToList();
        return new Transcript { Language = "en", Words = words, Segments = [new() { Start = 0, End = words.Count, Text = text }] };
    }

    private static IEnumerable<(string, double, double)> Timed(Transcript transcript) => transcript.Words.Select(w => (w.Text, w.Start, w.End));

    [Fact]
    public void A_misheard_word_gets_its_text_and_keeps_its_time()
    {
        var before = Say("Hello. The scram master helps.");
        var after = Corrections.Sentence(before, 2, "The Scrum Master helps.");

        Assert.Equal([("Hello.", 0, 0.8), ("The", 1, 1.8), ("Scrum", 2, 2.8), ("Master", 3, 3.8), ("helps.", 4, 4.8)], Timed(after));
        Assert.Equal("Hello. The Scrum Master helps.", Assert.Single(after.Segments).Text);
        Assert.Same(before.Words[1], after.Words[1]);
        Assert.Equal("scram", before.Words[2].Text);
    }

    [Fact]
    public void Words_that_become_more_or_fewer_share_the_time_they_had()
    {
        Assert.Equal([("We", 0, 0.8), ("use", 1, 1.8), ("Spring", 2, 2.48), ("Boot", 2.48, 2.8), ("now.", 3, 3.8)],
            Timed(Corrections.Sentence(Say("We use springboot now."), 1, "We use Spring Boot now.")).Select(w => (w.Item1, w.Item2, Math.Round(w.Item3, 2))));
        Assert.Equal([("We", 0, 0.8), ("use", 1, 1.8), ("Kubernetes", 2, 4.8), ("now.", 5, 5.8)],
            Timed(Corrections.Sentence(Say("We use cooper net ease now."), 1, "We use Kubernetes now.")));
    }

    [Theory]
    [InlineData("One two three.", "Zero one two three.")]
    [InlineData("One two three.", "One and two three.")]
    [InlineData("One two three.", "One two three four.")]
    [InlineData("One two three.", "two")]
    [InlineData("One two three.", "Something else entirely, and longer than before.")]
    [InlineData("a b a b a.", "b a a b b a c.")]
    public void Whatever_is_typed_comes_out_in_order_and_inside_the_old_time(string heard, string typed)
    {
        var after = Corrections.Sentence(Say(heard), 1, typed);

        Assert.Equal(typed, string.Join(' ', after.Words.Select(w => w.Text)));
        Assert.All(after.Words, w => Assert.True(w.End > w.Start));
        Assert.All(after.Words.Zip(after.Words.Skip(1)), pair => Assert.True(pair.Second.Start >= pair.First.End));
        Assert.InRange(after.Words[0].Start, 0, 10);
        Assert.True(after.Words[^1].End <= Say(heard).Words[^1].End);
    }

    [Fact]
    public void The_same_mistake_is_put_right_everywhere()
    {
        var (after, count) = Corrections.Everywhere(Say("Scram is “scram”, not scrambled. Scrum is Scram!"), new Misheard("scram", "Scrum"));

        Assert.Equal(3, count);
        Assert.Equal("Scrum is “Scrum”, not scrambled. Scrum is Scrum!", string.Join(' ', after.Words.Select(w => w.Text)));
        Assert.Equal(0, Corrections.Everywhere(after, new Misheard("scram", "Scrum")).Count);
        Assert.Equal(0, Corrections.Everywhere(after, new Misheard("scrum", "Scrum")).Count);

        var (joined, two) = Corrections.Everywhere(Say("The cooper netties, and Cooper Netties."), new Misheard("cooper netties", "Kubernetes"));
        Assert.Equal(2, two);
        Assert.Equal([("The", 0, 0.8), ("Kubernetes,", 1, 2.8), ("and", 3, 3.8), ("Kubernetes.", 4, 5.8)], Timed(joined));
    }

    [Fact]
    public void Without_word_times_the_segments_are_corrected()
    {
        var transcript = new Transcript { HasWordTimings = false, Segments = [new() { Start = 1, End = 3, Text = " The scram." }, new() { Start = 3, End = 4, Text = "Yes, scram!" }] };

        Assert.Equal("The Scrum.", Corrections.Sentence(transcript, 1, "The Scrum.").Segments[0].Text);
        var (after, count) = Corrections.Everywhere(transcript, new Misheard("Scram", "Scrum"));
        Assert.Equal(2, count);
        Assert.Equal("Yes, Scrum!", after.Segments[1].Text);
    }

    [Theory]
    [InlineData("The scram works.", "The Scrum works.", "scram", "Scrum")]
    [InlineData("In scrum.", "In Scrum.", "scrum", "Scrum")]
    [InlineData("With cooper netties.", "With Kubernetes.", "cooper netties", "Kubernetes")]
    [InlineData("The scram works.", "The scram, works.", null, null)]
    [InlineData("The scram works.", "The scram really works.", null, null)]
    [InlineData("A scram and a sprinkle.", "A Scrum and a sprint.", null, null)]
    public void What_was_misheard_is_recognized_when_it_is_one_thing(string before, string after, string? wrong, string? right) =>
        Assert.Equal(wrong is null ? null : new Misheard(wrong, right!), Corrections.Find(before, after));

    [Fact]
    public void Nonsense_is_explained()
    {
        Assert.Contains("no sentence 3", Assert.Throws<InvalidOperationException>(() => Corrections.Sentence(Say("One. Two."), 3, "x")).Message);
        Assert.Contains("cut it", Assert.Throws<InvalidOperationException>(() => Corrections.Sentence(Say("One. Two."), 1, "  ")).Message);
        Assert.Contains("Name the word", Assert.Throws<InvalidOperationException>(() => Corrections.Everywhere(Say("One."), new Misheard("...", "x"))).Message);
    }
}
