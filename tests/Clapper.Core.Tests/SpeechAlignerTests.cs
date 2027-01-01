using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Transcription;
using Xunit;

namespace PatBaumgartner.Clapper.Core.Tests;

/// <summary>The numbers come from a real whisper run on a voice with known pauses.</summary>
public class SpeechAlignerTests
{
    private static TranscriptWord Word(string text, double start, double end) => new() { Text = text, Start = start, End = end };

    [Fact]
    public void A_word_that_whisper_ends_too_early_lasts_until_the_silence()
    {
        var words = SpeechAligner.Align(
            [Word("repository.", 8.86, 9.97), Word("And", 12.72, 13.1)],
            [new SilenceGap(10.504, 12.86)]);

        Assert.Equal(10.504, words[0].End);
        Assert.Equal(12.86, words[1].Start);
    }

    [Fact]
    public void Words_piled_up_at_one_instant_share_the_time_of_the_next_one()
    {
        var words = SpeechAligner.Align([Word("then", 12.72, 12.72), Word("we", 12.72, 12.72), Word("we", 12.72, 12.72), Word("add", 12.72, 13.82)], []);

        Assert.Equal([12.72, 13.12, 13.32, 13.52], words.Select(w => w.Start));
        Assert.Equal(13.82, words[^1].End);
    }

    [Fact]
    public void A_silence_in_the_middle_of_nowhere_moves_nothing()
    {
        TranscriptWord[] words = [Word("one", 0, 1), Word("two", 20, 21)];

        var aligned = SpeechAligner.Align(words, [new SilenceGap(8, 12)]);

        Assert.Equal([(0.0, 1.0), (20.0, 21.0)], aligned.Select(w => (w.Start, w.End)));
    }

    [Fact]
    public void Silences_are_read_from_ffmpeg_output()
    {
        const string output = """
            [silencedetect @ 0x5d2f] silence_start: 1.28961
            [silencedetect @ 0x5d2f] silence_end: 1.95501 | silence_duration: 0.665397
            size=N/A time=00:00:24.56 bitrate=N/A speed= 900x
            [silencedetect @ 0x5d2f] silence_start: 23.78
            """;

        Assert.Equal([new SilenceGap(1.28961, 1.95501)], SpeechAligner.ParseSilences(output));
    }
}
