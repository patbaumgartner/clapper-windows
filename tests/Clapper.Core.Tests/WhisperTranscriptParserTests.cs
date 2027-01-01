using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Transcription;
using Xunit;

namespace PatBaumgartner.Clapper.Core.Tests;

public class WhisperTranscriptParserTests
{
    [Fact]
    public void Parses_offsets_in_milliseconds_into_word_timings()
    {
        const string json = """
        {
            "transcription": [
                { "timestamps": { "from": "00:00:00,000", "to": "00:00:02,000" },
                  "offsets": { "from": 0, "to": 2000 },
                  "text": " hello world" },
                { "timestamps": { "from": "00:00:02,000", "to": "00:00:03,500" },
                  "offsets": { "from": 2000, "to": 3500 },
                  "text": " and it passed" }
            ]
        }
        """;

        var transcript = WhisperTranscriptParser.Parse(json);

        Assert.Equal(2, transcript.Segments.Count);
        Assert.Equal("hello world", transcript.Segments[0].Text);
        Assert.Equal("and it passed", transcript.Segments[1].Text);

        // 5 words total, timings spread proportionally across each segment.
        Assert.Equal(5, transcript.Words.Count);
        Assert.Equal("hello", transcript.Words[0].Text);
        Assert.Equal(0.0, transcript.Words[0].Start, 3);
        Assert.True(transcript.Words[0].End > 0);
        Assert.True(transcript.Words[0].End <= 1.0 + 0.001, "first word of a 2s segment must end well before 2s");

        var last = transcript.Words[^1];
        Assert.Equal("passed", last.Text);
        Assert.InRange(last.End, 3.4, 3.501);
    }

    [Fact]
    public void Falls_back_to_timestamps_without_offsets()
    {
        const string json = """
        {
            "transcription": [
                { "timestamps": { "from": "00:00:01,000", "to": "00:00:03,000" }, "text": "late start" }
            ]
        }
        """;

        var transcript = WhisperTranscriptParser.Parse(json);

        Assert.Single(transcript.Segments);
        Assert.Equal(2, transcript.Words.Count); // "late" and "start"
        Assert.Equal(1.0, transcript.Words[0].Start, 3);
    }

    [Fact]
    public void Skips_empty_segments()
    {
        const string json = """
        {
            "transcription": [
                { "offsets": { "from": 0, "to": 1000 }, "text": "" },
                { "offsets": { "from": 1000, "to": 2000 }, "text": "real words" }
            ]
        }
        """;

        var transcript = WhisperTranscriptParser.Parse(json);

        Assert.Single(transcript.Segments);
        Assert.Equal(2, transcript.Words.Count);
    }

    [Fact]
    public void Missing_transcription_array_is_an_error()
    {
        Assert.Throws<InvalidDataException>(() => WhisperTranscriptParser.Parse("""{"foo": []}"""));
    }

    [Fact]
    public void Word_timings_never_go_backwards()
    {
        const string json = """
        {
            "transcription": [
                { "offsets": { "from": 0, "to": 10000 }, "text": "one two three four five" }
            ]
        }
        """;

        var transcript = WhisperTranscriptParser.Parse(json);

        for (var i = 1; i < transcript.Words.Count; i++)
        {
            Assert.True(transcript.Words[i].Start >= transcript.Words[i - 1].End - 0.001);
        }

        Assert.Equal(10.0, transcript.Words[^1].End, 1);
    }

    [Fact]
    public void Token_times_become_word_times_so_pauses_inside_a_sentence_show()
    {
        const string json = """
            {"result":{"language":"de"},"transcription":[{"offsets":{"from":0,"to":6000},"text":" Hallo Welt, ähm los",
             "tokens":[
              {"text":"[_BEG_]","offsets":{"from":0,"to":0}},
              {"text":" Hal","offsets":{"from":100,"to":300}},
              {"text":"lo","offsets":{"from":300,"to":500}},
              {"text":" Welt","offsets":{"from":600,"to":900}},
              {"text":",","offsets":{"from":900,"to":950}},
              {"text":" ähm","offsets":{"from":3000,"to":3400}},
              {"text":" los","offsets":{"from":3500,"to":3900}},
              {"text":"[_TT_300]","offsets":{"from":6000,"to":6000}}]}]}
            """;

        var transcript = WhisperTranscriptParser.Parse(json);

        Assert.Equal("de", transcript.Language);
        Assert.Equal(["Hallo", "Welt,", "ähm", "los"], transcript.Words.Select(w => w.Text));
        Assert.Equal((0.1, 0.5), (transcript.Words[0].Start, transcript.Words[0].End));
        Assert.Equal((0.95, 3.0), (transcript.FindGaps(1)[0].Start, transcript.FindGaps(1)[0].End));
    }

    [Fact]
    public void A_character_split_over_two_tokens_falls_back_to_the_segment_text()
    {
        const string json = """
            {"transcription":[{"offsets":{"from":0,"to":1000},"text":" 你好",
             "tokens":[{"text":" \uFFFD","offsets":{"from":0,"to":500}},{"text":"\uFFFD好","offsets":{"from":500,"to":1000}}]}]}
            """;

        Assert.Equal(["你", "好"], WhisperTranscriptParser.Parse(json).Words.Select(w => w.Text));
    }
}
