using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;
using PatBaumgartner.Clapper.Core.Runtime;

namespace PatBaumgartner.Clapper.Core.Export;

/// <summary>What ffprobe learned about a media file.</summary>
/// <param name="DurationSeconds">Duration in seconds, or null when unknown.</param>
/// <param name="Width">Video width in pixels, 0 when there is no video stream.</param>
/// <param name="Height">Video height in pixels, 0 when there is no video stream.</param>
/// <param name="HasAudio">True when the file has an audio stream.</param>
/// <param name="ColorSpace">Color matrix as ffprobe names it ("bt709", "smpte170m"), or null when the file does not say.</param>
/// <param name="Channels">Channels of the first audio stream, 0 without one.</param>
public readonly record struct VideoInfo(double? DurationSeconds, int Width, int Height, bool HasAudio, string? ColorSpace = null, int Channels = 0);

/// <summary>
/// Runs the real export: probe the source, build the ffmpeg command, run it.
/// All the thinking lives in <see cref="TimelineCompiler"/> and <see cref="FfmpegCommandBuilder"/>;
/// this class only moves bytes and reports errors.
/// </summary>
public sealed class FfmpegExporter
{
    private readonly IProcessRunner _runner;
    private readonly string _ffmpeg;
    private readonly string _ffprobe;

    public FfmpegExporter(IProcessRunner runner, string? ffmpegPath = null, string? ffprobePath = null)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _ffmpeg = ffmpegPath ?? ToolLocator.Ffmpeg;
        _ffprobe = ffprobePath ?? ToolLocator.Ffprobe;
    }

    /// <summary>Path of the ffmpeg executable to use.</summary>
    public string FfmpegPath => _ffmpeg;

    /// <summary>Reads duration, resolution and audio presence from a media file.</summary>
    public VideoInfo Probe(string mediaPath)
    {
        var result = _runner.Run(_ffprobe, FfmpegCommandBuilder.BuildProbeArguments(mediaPath), timeout: TimeSpan.FromMinutes(2));
        if (!result.Success)
        {
            throw new InvalidOperationException($"ffprobe failed for '{mediaPath}': {result.StdErr.Trim()}");
        }

        return ParseProbeJson(result.StdOut);
    }

    internal static VideoInfo ParseProbeJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        var width = 0;
        var height = 0;
        var hasAudio = false;
        string? colorSpace = null;
        var channels = 0;

        if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (var stream in streams.EnumerateArray())
            {
                var codecType = stream.TryGetProperty("codec_type", out var type) ? type.GetString() : null;
                if (codecType == "video" && width == 0)
                {
                    width = stream.TryGetProperty("width", out var w) ? w.GetInt32() : 0;
                    height = stream.TryGetProperty("height", out var h) ? h.GetInt32() : 0;
                    colorSpace = stream.TryGetProperty("color_space", out var space) ? space.GetString() : null;
                }
                else if (codecType == "audio" && !hasAudio)
                {
                    channels = stream.TryGetProperty("channels", out var count) ? count.GetInt32() : 0;
                    hasAudio = true;
                }
            }
        }

        double? duration = null;
        if (root.TryGetProperty("format", out var format)
            && format.TryGetProperty("duration", out var durationElement)
            && durationElement.ValueKind == JsonValueKind.String
            && double.TryParse(durationElement.GetString(), CultureInfo.InvariantCulture, out var parsed))
        {
            duration = parsed;
        }

        return new VideoInfo(duration, width, height, hasAudio, colorSpace, channels);
    }

    /// <summary>
    /// Renders a plan. The file appears under its final name only when it is complete: a canceled or
    /// failed render never leaves something that looks like a finished export.
    /// </summary>
    /// <param name="request">What to render.</param>
    /// <param name="progress">Receives the finished share of the video, 0 to 1.</param>
    /// <param name="cancellationToken">Stops ffmpeg and removes the partial file.</param>
    /// <returns>The ffmpeg exit result; check <see cref="ProcessResult.Success"/>.</returns>
    public ProcessResult Export(RenderRequest request, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        WriteWhenComplete(
            request.OutputPath,
            partialPath => FfmpegCommandBuilder.BuildExportArguments(request with { OutputPath = partialPath }),
            request.Segments.Sum(s => s.OutputDuration), progress, cancellationToken);

    /// <summary>
    /// Joins rendered takes into one file, under the same promise as <see cref="Export"/>. The parts
    /// must lie in one folder; the list and the chapters are written next to them.
    /// </summary>
    public ProcessResult Join(
        IReadOnlyList<JoinPart> parts,
        IReadOnlyList<(double At, string Title)> chapters,
        ExportProfile profile,
        string outputPath,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(parts[0].Path))!;
        var duration = parts.Sum(p => p.Duration);
        var listPath = Path.Combine(folder, "takes.txt");
        File.WriteAllText(listPath, TakeJoin.BuildList(parts));

        string? chaptersPath = null;
        if (chapters.Count > 0 && !profile.IsGif)
        {
            chaptersPath = Path.Combine(folder, "chapters.txt");
            ChapterFile.Write(chaptersPath, chapters, duration);
        }

        return WriteWhenComplete(
            outputPath,
            partialPath => TakeJoin.BuildArguments(parts, listPath, chaptersPath, profile, partialPath),
            duration, progress, cancellationToken);
    }

    private ProcessResult WriteWhenComplete(
        string outputPath, Func<string, IReadOnlyList<string>> buildArguments, double duration, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        EnsureOutputDirectory(outputPath);

        var partialPath = Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(outputPath))!,
            $".{Path.GetFileNameWithoutExtension(outputPath)}.partial{Path.GetExtension(outputPath)}");
        var arguments = buildArguments(partialPath).ToList();
        var scriptPath = MoveLongFilterToFile(arguments);
        arguments.InsertRange(0, ["-hide_banner", "-nostats", "-progress", "pipe:1"]);
        var furthest = 0.0;

        try
        {
            var result = _runner.Run(_ffmpeg, arguments,
                timeout: TimeSpan.FromSeconds(Math.Max(7200, duration * 20)),
                onOutputLine: line => ReportProgress(line, duration, progress, ref furthest),
                cancellationToken: cancellationToken);

            if (result.Success)
            {
                File.Move(partialPath, outputPath, overwrite: true);
            }

            return result;
        }
        finally
        {
            File.Delete(partialPath);
            if (scriptPath is not null)
            {
                File.Delete(scriptPath);
            }
        }
    }

    /// <summary>
    /// Windows refuses command lines over 32,767 characters, which a long tutorial with a few
    /// hundred cuts reaches. Beyond a safe size the filter graph goes into a file instead.
    /// </summary>
    private string? MoveLongFilterToFile(List<string> arguments)
    {
        const int safeLength = 20_000;
        var index = arguments.IndexOf("-filter_complex");
        if (index < 0 || arguments[index + 1].Length < safeLength)
        {
            return null;
        }

        var path = Path.Combine(Path.GetTempPath(), $"clapper-filter-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, arguments[index + 1]);

        // ffmpeg 7 introduced the "-/option file" form; later releases removed the old script option.
        arguments[index] = MajorVersion() is < 7 ? "-filter_complex_script" : "-/filter_complex";
        arguments[index + 1] = path;
        return path;
    }

    /// <summary>First line of <c>ffmpeg -version</c>, for diagnostics.</summary>
    public string Version()
    {
        var result = _runner.Run(_ffmpeg, ["-version"], timeout: TimeSpan.FromSeconds(30));
        return result.StdOut.Split('\n')[0].Trim();
    }

    /// <summary>True when this ffmpeg can draw titles and burned-in captions. Some builds leave that out.</summary>
    public bool CanDrawText()
    {
        var filters = _runner.Run(_ffmpeg, ["-hide_banner", "-filters"], timeout: TimeSpan.FromSeconds(30)).StdOut;
        return filters.Contains(" drawtext ", StringComparison.Ordinal) && filters.Contains(" subtitles ", StringComparison.Ordinal);
    }

    /// <summary>The release number, or null for development builds ("N-118896-g…"), which are always recent.</summary>
    private int? MajorVersion()
    {
        var match = Regex.Match(Version(), @"^ffmpeg version n?(\d+)\.");
        return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    internal static void ReportProgress(string line, double duration, IProgress<double>? progress, ref double furthest)
    {
        const string key = "out_time_us=";
        if (progress is not null
            && duration > 0
            && line.StartsWith(key, StringComparison.Ordinal)
            && long.TryParse(line.AsSpan(key.Length), CultureInfo.InvariantCulture, out var microseconds))
        {
            // ffmpeg 9 reports the time of the last packet, which can be a little earlier than the one before.
            furthest = Math.Max(furthest, Math.Clamp(microseconds / 1_000_000.0 / duration, 0, 1));
            progress.Report(furthest);
        }
    }

    /// <summary>
    /// Embeds chapters into an already-rendered file without re-encoding. Writes to a temporary
    /// file first and moves it over the target, so a failed mux never destroys the export.
    /// </summary>
    public ProcessResult MuxChapters(string videoPath, string chaptersFilePath, string targetPath, TimeSpan? timeout = null)
    {
        var tempPath = targetPath + ".chapters-tmp.mp4";
        var result = _runner.Run(_ffmpeg, FfmpegCommandBuilder.BuildChapterMuxArguments(videoPath, chaptersFilePath, tempPath),
            timeout: timeout ?? TimeSpan.FromMinutes(10));

        if (result.Success)
        {
            File.Move(tempPath, targetPath, overwrite: true);
        }
        else if (File.Exists(tempPath))
        {
            File.Delete(tempPath);
        }

        return result;
    }

    /// <summary>Arguments that extract a single PNG frame at <paramref name="time"/> seconds.</summary>
    public static IReadOnlyList<string> BuildFrameArguments(string videoPath, double time, string outputPath) =>
    [
        "-y",
        "-ss", time.ToString("0.###", CultureInfo.InvariantCulture),
        "-i", videoPath,
        "-frames:v", "1", "-update", "1",
        outputPath,
    ];

    /// <summary>Writes one frame of the video to a PNG file.</summary>
    public ProcessResult ExtractFrame(string videoPath, double time, string outputPath, TimeSpan? timeout = null)
    {
        ExportService.RequireExtension(outputPath, "png");
        EnsureOutputDirectory(outputPath);
        return _runner.Run(_ffmpeg, BuildFrameArguments(videoPath, time, outputPath), timeout: timeout ?? TimeSpan.FromMinutes(2));
    }

    /// <summary>Takes one JPEG of the video, with these areas hidden the way an export hides them.</summary>
    internal ProcessResult ExtractPicture(
        string videoPath, double time, string outputPath, int width, IReadOnlyList<EditRegion> hidden, int sourceWidth, int sourceHeight, CancellationToken cancellationToken) =>
        _runner.Run(_ffmpeg,
            ["-y", "-v", "error", "-ss", time.ToString("0.###", CultureInfo.InvariantCulture), "-i", videoPath,
                "-filter_complex", FfmpegCommandBuilder.PictureFilter(width, hidden, sourceWidth, sourceHeight), "-map", "[out]",
                "-frames:v", "1", "-update", "1", "-q:v", "3", outputPath],
            timeout: TimeSpan.FromMinutes(2), cancellationToken: cancellationToken);

    private static void EnsureOutputDirectory(string outputPath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }
}
