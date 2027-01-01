using System.Text;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;
using PatBaumgartner.Clapper.Core.Export;
using PatBaumgartner.Clapper.Core.Transcription;
using Xunit;

namespace PatBaumgartner.Clapper.Core.Tests;

public sealed class LanguageTests
{
    /// <summary>Every piece takes 0.4 s, with 0.1 s before the next.</summary>
    private static Transcript Say(string language, string text) => new()
    {
        Language = language,
        Words = Writing.Pieces(text).Select((w, i) => new TranscriptWord { Start = i * 0.5, End = (i * 0.5) + 0.4, Text = w }).ToList(),
    };

    private static IEnumerable<string> CutWords(Transcript transcript)
    {
        var cuts = RoughCutEngine.Propose("take-1", transcript, [], transcript.Words[^1].End);
        return transcript.Words.Where(w => cuts.Any(c => c.Kind == EditKind.Cut && (w.Start + w.End) / 2 is var m && m >= c.Start && m < c.End)).Select(w => w.Text);
    }

    [Theory]
    [InlineData("en", "So um we start at ten", "um")]
    [InlineData("de", "Wir ähm treffen uns um zehn Uhr", "ähm")]
    [InlineData("de-CH", "Wir äh treffen uns um zehn Uhr", "äh")]
    [InlineData("de", "Alle, die die Prüfung schreiben, kommen kommen heute", "kommen")]
    [InlineData("pt", "É um livro em português hã muito bom", "hã")]
    [InlineData("fr", "Nous nous voyons euh demain", "euh")]
    [InlineData("ru", "Мы эээ начинаем", "эээ")]
    [InlineData("it", "Andiamo ehm piano piano", "ehm")]
    [InlineData("hi", "वह धीरे धीरे चलता है", null)]
    [InlineData("auto", "So uh we start", "uh")]
    public void Only_what_is_no_word_in_the_language_is_a_filler(string language, string text, string? cut) =>
        Assert.Equal(cut is null ? [] : [cut], CutWords(Say(language, text)));

    [Theory]
    [InlineData("ja", "今日は晴れです。明日は雨ですか？はい。", "今日は晴れです。|明日は雨ですか？|はい。")]
    [InlineData("zh", "我们开始吧！“好的。”谢谢。", "我们开始吧！|“好的。”|谢谢。")]
    [InlineData("hi", "यह पहला है। यह दूसरा है।", "यह पहला है।|यह दूसरा है।")]
    [InlineData("ar", "كيف حالك؟ أنا بخير.", "كيف حالك؟|أنا بخير.")]
    [InlineData("pl", "To jest 3. rozdział. Koniec.", "To jest 3. rozdział.|Koniec.")]
    [InlineData("fr", "Vous venez ? Oui, à 10 h.", "Vous venez ?|Oui, à 10 h.")]
    [InlineData("es", "¿Qué es? ¡Scrum!", "¿Qué es?|¡Scrum!")]
    public void Sentences_end_the_way_the_language_ends_them(string language, string text, string sentences) =>
        Assert.Equal(sentences.Split('|'), Sentences.Split(Say(language, text)).Select(s => s.Text));

    [Theory]
    [InlineData("今日は Scrum を学びます。")]
    [InlineData("私はJavaとC#が好きです。")]
    [InlineData("告成,没有人,“好的”。")]
    [InlineData("สวัสดีครับ วันนี้เรียน")]
    [InlineData("안녕하세요. 오늘은 날씨가 좋습니다.")]
    public void Pieces_join_to_a_text_without_strange_spaces(string text)
    {
        var joined = Writing.Join(Writing.Pieces(text));

        Assert.Equal(text.Replace(" ", string.Empty), joined.Replace(" ", string.Empty));
        Assert.DoesNotMatch(@"[\u3000-\u9FFF][,。”]* [“\u3000-\u9FFF]", joined);
    }

    [Fact]
    public void Characters_that_whisper_splits_over_two_tokens_become_whole_again()
    {
        // 你 is E4 BD A0; whisper writes the bytes of a token as they are.
        byte[] Token(byte[] text, int from, int to) =>
            [.. "{\"text\":\""u8, .. text, .. Encoding.UTF8.GetBytes($"\",\"offsets\":{{\"from\":{from},\"to\":{to}}}}}")];
        var path = Path.GetTempFileName();
        File.WriteAllBytes(path,
        [
            .. "{\"result\":{\"language\":\"zh\"},\"transcription\":[{\"offsets\":{\"from\":0,\"to\":4000},\"text\":\"你好，世界\",\"tokens\":["u8,
            .. Token([0xE4, 0xBD], 0, 400), .. ","u8, .. Token([0xA0], 400, 500), .. ","u8, .. Token("好"u8.ToArray(), 500, 900), .. ","u8,
            .. Token("，"u8.ToArray(), 900, 1000), .. ","u8, .. Token("世界"u8.ToArray(), 3000, 4000), .. "]}]}"u8,
        ]);

        var transcript = WhisperTranscriptParser.ParseFile(path);
        File.Delete(path);

        Assert.Equal([("你", 0, 0.5), ("好，", 0.5, 1), ("世界", 3, 4)], transcript.Words.Select(w => (w.Text, w.Start, w.End)));
        Assert.Equal("你好，世界", transcript.Segments[0].Text);
        Assert.Equal("你好，世界", Assert.Single(Sentences.Split(new Transcript { Language = "zh", Words = [.. transcript.Words.Take(2), new() { Start = 1.2, End = 2, Text = "世界" }] })).Text);
    }

    [Fact]
    public void Captions_without_spaces_are_short_enough_and_break_into_lines()
    {
        var transcript = Say("ja", string.Concat(Enumerable.Repeat("今日はスクラムの基本を学びます", 4)) + "。");
        for (var i = 0; i < transcript.Words.Count; i++)
        {
            transcript.Words[i] = new TranscriptWord { Start = i * 0.1, End = (i * 0.1) + 0.1, Text = transcript.Words[i].Text };
        }

        var cues = CaptionBuilder.Build(transcript, [new RenderSegment("take-1", 0, 60, 1)]);

        Assert.True(cues.Count >= 2);
        Assert.All(cues, c => Assert.True(Writing.Width(c.Text) <= 64 && !c.Text.Contains(' ')));
        var lines = CaptionBuilder.ToSrt(cues).Split('\n').Where(l => l.Any(Writing.IsUnspaced)).ToList();
        Assert.All(lines, l => Assert.True(Writing.Width(l) <= 42, l));
        Assert.Equal(string.Concat(transcript.Words.Select(w => w.Text)), string.Concat(lines));
    }

    [Fact]
    public void A_misheard_word_is_corrected_without_spaces_too()
    {
        var transcript = Say("ja", "今日は巣暗無です。巣暗無！");

        var (after, count) = Corrections.Everywhere(transcript, new Misheard("巣暗無", "スクラム"));
        Assert.Equal(2, count);
        Assert.Equal("今日はスクラムです。スクラム！", Writing.Join(after.Words.Select(w => w.Text)));
        Assert.Equal(transcript.Words[^1].End, after.Words[^1].End);

        var one = Corrections.Sentence(transcript, 1, "今日はスクラムです。");
        Assert.Equal(transcript.Words[1].Start, one.Words[1].Start);
        Assert.Equal(new Misheard("巣暗無", "スクラム"), Corrections.Find("今日は巣暗無です。", "今日はスクラムです。"));
    }

    [Theory]
    [InlineData(null, "auto")]
    [InlineData("auto", "auto")]
    [InlineData("de-CH", "de")]
    [InlineData("DE", "de")]
    [InlineData("nb_NO", "no")]
    [InlineData("German", "de")]
    [InlineData("Deutsch", "de")]
    public void A_language_may_be_named_in_many_ways(string? name, string code) => Assert.Equal(code, SpokenLanguages.ToWhisper(name));

    [Fact]
    public void Every_language_has_a_name_and_an_unknown_one_an_explanation()
    {
        Assert.True(SpokenLanguages.All.Count >= 99);
        Assert.All(SpokenLanguages.All, l => Assert.NotEmpty(l.Name));
        Assert.Contains(new SpokenLanguage("de", "Deutsch"), SpokenLanguages.All);
        Assert.Contains("not a language whisper knows", Assert.Throws<InvalidOperationException>(() => SpokenLanguages.ToWhisper("klingon")).Message);
    }

    [Fact]
    public void A_model_that_only_knows_English_is_known_by_its_name()
    {
        Assert.True(TranscriptionService.IsEnglishOnly("/models/ggml-small.en-q5_1.bin"));
        Assert.False(TranscriptionService.IsEnglishOnly("/models/ggml-small-q5_1.bin"));
    }

    [SkippableTheory]
    [InlineData("今日は", "YuGothB.ttc")]
    [InlineData("你好", "msyhbd.ttc")]
    [InlineData("안녕", "malgunbd.ttf")]
    [InlineData("Grüße, Привет, مرحبا", "segoeuib.ttf")]
    public void Titles_get_a_font_that_has_their_letters(string title, string font)
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "The fonts are those of Windows.");
        Assert.EndsWith(font, FfmpegCommandBuilder.ResolveTitleFont(title), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("[00:00:06.560 --> 00:00:11.820]   36 der 116 Teilnehmer", 11.82)]
    [InlineData("[00:59:58.000 --> 01:00:02.500]  text", 3602.5)]
    [InlineData("whisper_init: loading", null)]
    [InlineData("", null)]
    public void What_was_heard_so_far_is_read_from_the_output(string line, double? seconds) =>
        Assert.Equal(seconds, TranscriptionService.HeardUntil(line));
}
