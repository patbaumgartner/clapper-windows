using System.Text.Json;
using Clapper.Core.Domain;
using Clapper.Core.Editing;
using Clapper.Core.Runtime;

namespace Clapper.Core.Export;

/// <summary>What ffprobe learned about a media file.</summary>
/// <param name="DurationSeconds">Duration in seconds, or null when unknown.</param>
/// <param name="Width">Video width in pixels, 0 when there is no video stream.</param>
/// <param name="Height">Video height in pixels, 0 when there is no video stream.</param>
/// <param name="HasAudio">True when the file has an audio stream.</param>
public readonly record struct VideoInfo(double? DurationSeconds, int Width, int Height, bool HasAudio);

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
        _ffmpeg = ffmpegPath ?? DefaultFfmpegPath();
        _ffprobe = ffprobePath ?? DefaultFfprobePath();
    }

    /// <summary>Path of the ffmpeg executable to use.</summary>
    public string FfmpegPath => _ffmpeg;

    private static string DefaultFfmpegPath() =>
        OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";

    private static string DefaultFfprobePath() =>
        OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe";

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

        if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (var stream in streams.EnumerateArray())
            {
                var codecType = stream.TryGetProperty("codec_type", out var type) ? type.GetString() : null;
                if (codecType == "video" && width == 0)
                {
                    width = stream.TryGetProperty("width", out var w) ? w.GetInt32() : 0;
                    height = stream.TryGetProperty("height", out var h) ? h.GetInt32() : 0;
                }
                else if (codecType == "audio")
                {
                    hasAudio = true;
                }
            }
        }

        double? duration = null;
        if (root.TryGetProperty("format", out var format)
            && format.TryGetProperty("duration", out var durationElement)
            && durationElement.ValueKind == JsonValueKind.String
            && double.TryParse(durationElement.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var parsed))
        {
            duration = parsed;
        }

        return new VideoInfo(duration, width, height, hasAudio);
    }

    /// <summary>
    /// Renders the plan into <paramref name="outputPath"/>.
    /// </summary>
    /// <returns>The ffmpeg exit result; check <see cref="ProcessResult.Success"/>.</returns>
    public ProcessResult Export(
        string inputPath,
        IReadOnlyList<RenderSegment> segments,
        ExportProfile profile,
        string outputPath,
        VideoInfo source,
        TimeSpan? timeout = null,
        IReadOnlyList<EditProposal>? titles = null,
        BrandKit? brandKit = null)
    {
        var sourceWidth = source.Width > 0 ? source.Width : 1920;
        var sourceHeight = source.Height > 0 ? source.Height : 1080;

        EnsureOutputDirectory(outputPath);

        var arguments = FfmpegCommandBuilder.BuildExportArguments(
            inputPath, segments, profile, outputPath, sourceWidth, sourceHeight, source.HasAudio, titles, brandKit);

        var exportTimeout = timeout ?? TimeSpan.FromHours(2);
        return _runner.Run(_ffmpeg, arguments, timeout: exportTimeout);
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
        "-ss", time.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
        "-i", videoPath,
        "-frames:v", "1",
        outputPath,
    ];

    /// <summary>Writes one frame of the video to a PNG file.</summary>
    public ProcessResult ExtractFrame(string videoPath, double time, string outputPath, TimeSpan? timeout = null)
    {
        EnsureOutputDirectory(outputPath);
        return _runner.Run(_ffmpeg, BuildFrameArguments(videoPath, time, outputPath), timeout: timeout ?? TimeSpan.FromMinutes(2));
    }

    private static void EnsureOutputDirectory(string outputPath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }
}
