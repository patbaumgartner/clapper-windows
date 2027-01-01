using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;
using PatBaumgartner.Clapper.Core.Runtime;
using PatBaumgartner.Clapper.Core.Storage;
using PatBaumgartner.Clapper.Core.Transcription;
using Xunit;

namespace PatBaumgartner.Clapper.Core.Tests;

public sealed class KnownWordsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("clapper-words-").FullName;
    private readonly ProjectStore _store;
    private readonly string _project;

    public KnownWordsTests()
    {
        _store = new ProjectStore(_root);
        _project = _store.CreateProject("Course").Id;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private IEnumerable<string> Words => _store.LoadProject(_project)!.Words ?? [];

    [Fact]
    public void Names_and_terms_are_learned_from_corrections_but_common_words_are_not()
    {
        KnownWords.Learn(_store, _project, new Misheard("scram", "Scrum"));
        KnownWords.Learn(_store, _project, new Misheard("a", "the"));
        KnownWords.Learn(_store, _project, new Misheard("巣暗無", "スクラム"));
        KnownWords.Learn(_store, _project, null);
        KnownWords.Learn(_store, _project, new Misheard("scram", "Scrum"));

        Assert.Equal(["スクラム", "Scrum"], Words);
    }

    [Fact]
    public void A_list_with_commas_becomes_terms_and_an_empty_one_removes_them()
    {
        KnownWords.Add(_store, _project, KnownWords.Parse(" Scrum, Spring Boot,,Scrum\nKubernetes "));
        Assert.Equal(["Scrum", "Spring Boot", "Kubernetes"], Words);

        KnownWords.Set(_store, _store.LoadProject(_project)!, []);
        Assert.Empty(Words);
        Assert.Null(KnownWords.Prompt(_store.LoadProject(_project)!));
    }

    [Fact]
    public void The_newest_words_win_when_there_are_too_many()
    {
        KnownWords.Add(_store, _project, Enumerable.Range(1, 300).Select(i => $"Term{i}"));

        var prompt = KnownWords.Prompt(_store.LoadProject(_project)!)!;
        Assert.Equal(100, Words.Count());
        Assert.EndsWith("Term299, Term300.", prompt);
        Assert.True(prompt.Length <= 510);
    }

    [Theory]
    [InlineData("usage: --prompt PROMPT --carry-initial-prompt", "--prompt|Scrum.|--carry-initial-prompt")]
    [InlineData("usage: --prompt PROMPT", "--prompt|Scrum.")]
    public void Whisper_is_told_the_words_and_reports_how_far_it_is(string help, string expected)
    {
        KnownWords.Add(_store, _project, ["Scrum"]);
        var take = _store.CreateTake(_project, "Week 1");
        (take.VideoFile, take.DurationSeconds) = ("video.mp4", 20);
        _store.SaveTake(_project, take);
        File.WriteAllText(Path.Combine(_store.TakeDirectory(_project, take.Id), "video.mp4"), string.Empty);
        var whisper = new FakeWhisper(help);
        var progress = new Collected();

        new TranscriptionService(whisper, "ffmpeg").Transcribe(_store, _project, take.Id,
            new TranscriptionOptions { WhisperPath = "whisper", ModelPath = "model.bin" }, progress);

        Assert.Equal(expected.Split('|'), whisper.Arguments.SkipWhile(a => a != "--prompt"));
        Assert.Equal([0.25, 0.99, 1], progress.Values);
    }

    private sealed class Collected : IProgress<double>
    {
        public List<double> Values { get; } = [];

        public void Report(double value) => Values.Add(value);
    }

    private sealed class FakeWhisper(string help) : IProcessRunner
    {
        public IReadOnlyList<string> Arguments { get; private set; } = [];

        public ProcessResult Run(string fileName, IEnumerable<string> arguments, TimeSpan? timeout = null, string? workingDirectory = null,
            Action<string>? onOutputLine = null, CancellationToken cancellationToken = default)
        {
            var list = arguments.ToList();
            if (list is ["--help"])
            {
                return new ProcessResult(0, string.Empty, help, false);
            }

            if (fileName == "whisper")
            {
                Arguments = list;
                onOutputLine?.Invoke("[00:00:00.000 --> 00:00:05.000]  Scrum");
                onOutputLine?.Invoke("[00:00:05.000 --> 00:00:21.000]  works.");
                File.WriteAllText(list[list.IndexOf("-of") + 1] + ".json", """{"result":{"language":"en"},"transcription":[]}""");
            }

            return new ProcessResult(0, string.Empty, string.Empty, false);
        }
    }
}
