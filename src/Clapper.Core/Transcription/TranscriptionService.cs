using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Export;
using PatBaumgartner.Clapper.Core.Runtime;
using PatBaumgartner.Clapper.Core.Storage;

namespace PatBaumgartner.Clapper.Core.Transcription;

/// <summary>How to transcribe. Everything has a sensible default.</summary>
public sealed record TranscriptionOptions
{
    /// <summary>Path of whisper-cli; null searches PATH.</summary>
    public string? WhisperPath { get; init; }

    /// <summary>Model name such as "ggml-small"; null takes the most accurate one that is installed.</summary>
    public string? Model { get; init; }

    /// <summary>Path of a model file; wins over <see cref="Model"/>.</summary>
    public string? ModelPath { get; init; }

    /// <summary>Spoken language such as "en" or "de"; "auto" lets whisper listen first.</summary>
    public string Language { get; init; } = "auto";
}

/// <summary>Local speech to text: ffmpeg extracts the audio, whisper.cpp writes down the words. Nothing is uploaded.</summary>
public sealed class TranscriptionService(IProcessRunner runner, string? ffmpegPath = null)
{
    private readonly string _ffmpeg = ffmpegPath ?? ToolLocator.Ffmpeg;

    /// <summary>Where whisper models are looked up, and where to put one.</summary>
    public static string ModelDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".clapper", "models");

    /// <summary>Transcribes a take and saves the transcript with it.</summary>
    public Transcript Transcribe(
        ProjectStore store, string projectId, string takeId, TranscriptionOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new TranscriptionOptions();
        var project = store.LoadProject(projectId) ?? throw new InvalidOperationException($"Project '{projectId}' not found.");
        var take = store.LoadTake(projectId, takeId) ?? throw new InvalidOperationException($"Take '{takeId}' not found.");
        if (!take.HasAudio)
        {
            throw new InvalidOperationException("This take has no sound, so there is nothing to transcribe.");
        }

        var videoPath = ExportService.ResolveVideoPath(store, project, take);
        var whisper = options.WhisperPath ?? ToolLocator.Whisper ?? throw new InvalidOperationException(
            $"whisper.cpp was not found. {ToolLocator.WhisperInstallHint}");
        var model = options.ModelPath ?? FindModel(options.Model);

        var workFile = Path.Combine(Path.GetTempPath(), $"clapper-whisper-{Guid.NewGuid():N}");
        try
        {
            // whisper listens to 16 kHz mono. The same pass reports the silences.
            var extracted = RunOrExplain(_ffmpeg,
                ["-y", "-hide_banner", "-nostats", "-i", videoPath, "-vn", "-ac", "1", "-ar", "16000", "-af", SpeechAligner.SilenceFilter, workFile + ".wav"],
                "The audio could not be extracted", cancellationToken);

            // -ojf writes a time for every token; that is where word timings come from.
            RunOrExplain(whisper, ["-m", model, "-f", workFile + ".wav", "-l", options.Language, "-ojf", "-of", workFile],
                "whisper failed", cancellationToken);

            var transcript = WhisperTranscriptParser.Parse(File.ReadAllText(workFile + ".json"), options.Language);
            transcript.Words = SpeechAligner.Align(transcript.Words, SpeechAligner.ParseSilences(extracted.StdErr));
            store.SaveTranscript(projectId, takeId, transcript);
            take.Status = TakeStatus.Transcribed;
            store.SaveTake(projectId, take);
            return transcript;
        }
        finally
        {
            // The voice of the user must not stay behind in a temp folder.
            File.Delete(workFile + ".wav");
            File.Delete(workFile + ".json");
        }
    }

    /// <summary>The model file to use, or an error that says where to get one.</summary>
    public static string FindModel(string? name = null) =>
        TryFindModel(name) ?? throw new InvalidOperationException(
            $"No whisper model{(name is null ? string.Empty : $" '{name}'")} found. Get one with: clapper setup whisper. "
            + $"Or put another ggml model into {ModelDirectory}");

    /// <summary>The model file to use, or null when there is none.</summary>
    public static string? TryFindModel(string? name = null)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] directories =
        [
            ModelDirectory,
            Path.Combine(ToolLocator.ToolsDirectory, "models"),
            Path.Combine(home, "whisper.cpp", "models"),
            Path.Combine(AppContext.BaseDirectory, "models"),
        ];
        var models = directories
            .Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "ggml-*.bin"))
            .Where(f => !Path.GetFileName(f).Contains("for-tests", StringComparison.Ordinal))
            .ToList();

        return name is null
            ? models.MaxBy(f => new FileInfo(f).Length) // whisper models get better with size
            : models.FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), name, StringComparison.OrdinalIgnoreCase));
    }

    private ProcessResult RunOrExplain(string fileName, IEnumerable<string> arguments, string problem, CancellationToken cancellationToken)
    {
        var result = runner.Run(fileName, arguments, timeout: TimeSpan.FromHours(6), cancellationToken: cancellationToken);
        if (!result.Success)
        {
            var lines = result.StdErr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            throw new InvalidOperationException($"{problem} (exit {result.ExitCode}): {string.Join(' ', lines.TakeLast(3))}");
        }

        return result;
    }
}
