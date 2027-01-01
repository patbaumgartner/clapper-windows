using System.Globalization;
using System.Text.RegularExpressions;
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

    /// <summary>Spoken language such as "en", "de" or "de-CH"; "auto" lets whisper listen first.</summary>
    public string Language { get; init; } = SpokenLanguages.Detect;
}

/// <summary>Local speech to text: ffmpeg extracts the audio, whisper.cpp writes down the words. Nothing is uploaded.</summary>
public sealed partial class TranscriptionService(IProcessRunner runner, string? ffmpegPath = null)
{
    private readonly string _ffmpeg = ffmpegPath ?? ToolLocator.Ffmpeg;

    /// <summary>Where whisper models are looked up, and where to put one.</summary>
    public static string ModelDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".clapper", "models");

    /// <summary>Transcribes a take and saves the transcript with it. Progress is the share of the take that was heard.</summary>
    public Transcript Transcribe(
        ProjectStore store, string projectId, string takeId, TranscriptionOptions? options = null, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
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
        var language = SpokenLanguages.ToWhisper(options.Language);
        var model = options.ModelPath ?? FindModel(options.Model, language);

        var workFile = Path.Combine(Path.GetTempPath(), $"clapper-whisper-{Guid.NewGuid():N}");
        try
        {
            // whisper listens to 16 kHz mono. The same pass reports the silences.
            var extracted = RunOrExplain(_ffmpeg,
                ["-y", "-hide_banner", "-nostats", "-i", videoPath, "-vn", "-ac", "1", "-ar", "16000", "-af", SpeechAligner.SilenceFilter, workFile + ".wav"],
                "The audio could not be extracted", cancellationToken);

            // -ojf writes a time for every token; that is where word timings come from.
            RunOrExplain(whisper, ["-m", model, "-f", workFile + ".wav", "-l", language, "-ojf", "-of", workFile, .. TellWords(whisper, project)],
                "whisper failed", cancellationToken, line =>
                {
                    if (take.DurationSeconds > 0 && HeardUntil(line) is { } heard)
                    {
                        progress?.Report(Math.Clamp(heard / take.DurationSeconds, 0, 0.99));
                    }
                });
            progress?.Report(1);

            var transcript = WhisperTranscriptParser.ParseFile(workFile + ".json", language);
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

    /// <summary>The names and terms of the project, for the whole take where whisper can do that, else for its first half minute.</summary>
    private IEnumerable<string> TellWords(string whisper, Project project)
    {
        if (KnownWords.Prompt(project) is not { } prompt)
        {
            return [];
        }

        const string forAll = "--carry-initial-prompt";
        var help = runner.Run(whisper, ["--help"], timeout: TimeSpan.FromSeconds(30));
        return (help.StdOut + help.StdErr).Contains(forAll, StringComparison.Ordinal) ? ["--prompt", prompt, forAll] : ["--prompt", prompt];
    }

    /// <summary>The model file to use, or an error that says where to get one.</summary>
    public static string FindModel(string? name = null, string language = SpokenLanguages.Detect) =>
        TryFindModel(name, language) ?? throw new InvalidOperationException(
            $"No whisper model{(name is null ? string.Empty : $" '{name}'")} found. Get one with: clapper setup whisper. "
            + $"Or put another ggml model into {ModelDirectory}");

    /// <summary>
    /// The model file to use, or null when there is none. Models called "….en" only understand English,
    /// so they are left alone when another one is there, and never used for another language.
    /// </summary>
    public static string? TryFindModel(string? name = null, string language = SpokenLanguages.Detect)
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
            ? models
                .Where(f => !IsEnglishOnly(f) || language is "en" or SpokenLanguages.Detect)
                .OrderBy(f => IsEnglishOnly(f) && language != "en")
                .ThenByDescending(f => new FileInfo(f).Length) // whisper models get better with size
                .FirstOrDefault()
            : models.FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>whisper prints what it heard as it goes: "[00:00:06.560 --> 00:00:11.820]  text". Returns the end, in seconds.</summary>
    internal static double? HeardUntil(string line) =>
        HeardLine().Match(line) is { Success: true } match
            ? (int.Parse(match.Groups["h"].Value, CultureInfo.InvariantCulture) * 3600)
                + (int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture) * 60)
                + double.Parse(match.Groups["s"].Value, CultureInfo.InvariantCulture)
            : null;

    [GeneratedRegex(@"^\[[\d:.]+ --> (?<h>\d+):(?<m>\d\d):(?<s>\d\d\.\d+)\]")]
    private static partial Regex HeardLine();

    internal static bool IsEnglishOnly(string modelPath) => Path.GetFileName(modelPath).Contains(".en", StringComparison.OrdinalIgnoreCase);

    private ProcessResult RunOrExplain(string fileName, IEnumerable<string> arguments, string problem, CancellationToken cancellationToken, Action<string>? onOutputLine = null)
    {
        var result = runner.Run(fileName, arguments, timeout: TimeSpan.FromHours(6), onOutputLine: onOutputLine, cancellationToken: cancellationToken);
        if (!result.Success)
        {
            var lines = result.StdErr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            throw new InvalidOperationException($"{problem} (exit {result.ExitCode}): {string.Join(' ', lines.TakeLast(3))}");
        }

        return result;
    }
}
