using Clapper.Core.Domain;
using Clapper.Core.Transcription;
using Xunit;

namespace Clapper.Core.Tests;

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
}