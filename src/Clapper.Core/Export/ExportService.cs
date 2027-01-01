using System.Text.RegularExpressions;
using Clapper.Core.Domain;
using Clapper.Core.Editing;
using Clapper.Core.Runtime;
using Clapper.Core.Storage;

namespace Clapper.Core.Export;

/// <summary>
/// Outcome of one export run. Chapter-mux problems are warnings, not failures: the video itself
/// rendered, and a missing chapter list is not worth destroying a render over.
/// </summary>
/// <param name="Success">True when the video rendered.</param>
/// <param name="OutputPath">Where the file was written; null when nothing was rendered.</param>
/// <param name="SegmentCount">How many render segments the plan had.</param>
/// <param name="OutputDurationSeconds">Total duration of the rendered output.</param>
/// <param name="Warnings">Non-fatal problems (e.g. chapters could not be embedded).</param>
/// <param name="Error">Fatal problem text, when <see cref="Success"/> is false.</param>
public sealed record ExportResult(
    bool Success,
    string? OutputPath,
    int SegmentCount,
    double OutputDurationSeconds,
    IReadOnlyList<string> Warnings,
    string? Error)
{
    public static ExportResult Failure(string error) => new(false, null, 0, 0, [], error);
}

/// <summary>
/// The one export pipeline: resolve the take, probe its video, compile the accepted plan, collect
/// title overlays and chapters, render with ffmpeg, embed chapters, mark the take exported.
/// The CLI, the MCP server and the desktop app all go through here, so every surface renders
/// exactly the same thing.
/// </summary>
public sealed class ExportService
{
    private readonly FfmpegExporter _exporter;

    public ExportService(FfmpegExporter exporter) =>
        _exporter = exporter ?? throw new ArgumentNullException(nameof(exporter));

    /// <summary>The underlying exporter (its paths and probe helpers are useful to callers).</summary>
    public FfmpegExporter Exporter => _exporter;

    /// <summary>
    /// Exports one take into <paramref name="outputPath"/> (or a timestamped file in the project's
    /// exports folder). Throws <see cref="InvalidOperationException"/> when the project, take or
    /// video file cannot be resolved or nothing is left to render; returns
    /// <see cref="ExportResult.Success"/> = false when rendering itself fails.
    /// </summary>
    public ExportResult Export(
        ProjectStore store,
        string projectId,
        string takeId,
        ExportProfile profile,
        string? outputPath = null,
        ExportOptions? options = null,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        options ??= ExportOptions.Default;
        var project = store.LoadProject(projectId)
            ?? throw new InvalidOperationException($"Project '{projectId}' not found.");
        var take = store.LoadTake(projectId, takeId)
            ?? throw new InvalidOperationException($"Take '{takeId}' not found in project '{projectId}'.");

        var videoPath = ResolveVideoPath(store, project, take);
        var source = _exporter.Probe(videoPath);
        if (source.Width == 0 || source.Height == 0)
        {
            throw new InvalidOperationException($"'{videoPath}' has no picture to export.");
        }

        var plan = store.LoadPlan(projectId).Where(p => p.TakeId == takeId).ToList();
        var segments = CompileOrExplain(takeId, source.DurationSeconds ?? take.DurationSeconds, plan);
        var chapters = TimelineCompiler.MapChaptersToOutput(segments, TimelineCompiler.CompileChapters(plan));

        outputPath = Path.GetFullPath(outputPath ?? Path.Combine(
            store.ExportsDirectory(projectId),
            $"{DateTimeOffset.Now:yyyyMMdd-HHmmss}-{profile.Id}.{profile.Format}"));

        RequireExtension(outputPath, profile.Format);

        var warnings = new List<string>();
        var brandKit = UsableBrandKit(store, project, warnings);
        var cues = BuildCaptions(store, projectId, takeId, segments, options, warnings);
        var burnPath = options.Captions == CaptionMode.Burn && cues.Count > 0
            ? Path.Combine(Path.GetTempPath(), $"clapper-captions-{Guid.NewGuid():N}.srt")
            : null;

        try
        {
            if (burnPath is not null)
            {
                File.WriteAllText(burnPath, CaptionBuilder.ToSrt(cues));
            }

            var result = _exporter.Export(new RenderRequest
            {
                InputPath = videoPath,
                Segments = segments,
                Profile = profile,
                OutputPath = outputPath,
                SourceWidth = source.Width,
                SourceHeight = source.Height,
                SourceColorSpace = source.ColorSpace,
                HasAudio = source.HasAudio,
                Titles = plan.Where(p => p.Kind == EditKind.Title).ToList(),
                BrandKit = brandKit,
                CameraPath = options.Camera == CameraPosition.Off ? null : FindCamera(store, projectId, take),
                BurnCaptionsPath = burnPath,
                Options = options,
            }, progress, cancellationToken);

            if (!result.Success)
            {
                return new ExportResult(false, null, segments.Count, 0, warnings,
                    ExplainFailure(result));
            }
        }
        finally
        {
            if (burnPath is not null)
            {
                File.Delete(burnPath);
            }
        }

        WriteCaptionFile(outputPath, options.Captions, cues);

        if (chapters.Count > 0 && !profile.IsGif)
        {
            var muxWarning = EmbedChapters(_exporter, outputPath, chapters, segments.Sum(s => s.OutputDuration));
            if (muxWarning is not null)
            {
                warnings.Add(muxWarning);
            }
        }

        take.Status = TakeStatus.Exported;
        store.SaveTake(projectId, take);

        return new ExportResult(true, outputPath, segments.Count,
            Math.Round(segments.Sum(s => s.OutputDuration), 3), warnings, null);
    }

    /// <summary>
    /// Output paths can come from an agent. Insisting on the right extension means a wrong one
    /// can never replace a document or a config file with a video.
    /// </summary>
    public static void RequireExtension(string path, string extension)
    {
        if (!string.Equals(Path.GetExtension(path), "." + extension, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"The output file must end in .{extension}: {path}");
        }
    }

    /// <summary>The captions of a take in the time of its edited video. Empty without a transcript.</summary>
    public static IReadOnlyList<CaptionCue> PreviewCaptions(ProjectStore store, string projectId, string takeId)
    {
        var take = store.LoadTake(projectId, takeId)
            ?? throw new InvalidOperationException($"Take '{takeId}' not found in project '{projectId}'.");
        var transcript = store.LoadTranscript(projectId, takeId);
        return transcript is null
            ? []
            : CaptionBuilder.Build(transcript, TimelineCompiler.Compile(takeId, take.DurationSeconds, store.LoadPlan(projectId)));
    }

    /// <summary>Writes captions next to a video: same name, .srt or .vtt. Other modes write nothing.</summary>
    public static string? WriteCaptionFile(string videoPath, CaptionMode mode, IReadOnlyList<CaptionCue> cues)
    {
        if (cues.Count == 0 || mode is not (CaptionMode.Srt or CaptionMode.Vtt))
        {
            return null;
        }

        var isSrt = mode == CaptionMode.Srt;
        var path = Path.ChangeExtension(videoPath, isSrt ? ".srt" : ".vtt");
        File.WriteAllText(path, isSrt ? CaptionBuilder.ToSrt(cues) : CaptionBuilder.ToVtt(cues));
        return path;
    }

    private static IReadOnlyList<RenderSegment> CompileOrExplain(string takeId, double duration, IReadOnlyList<EditProposal> plan)
    {
        var segments = TimelineCompiler.Compile(takeId, duration, plan);
        return segments.Count > 0
            ? segments
            : throw new InvalidOperationException("The accepted cuts remove the whole take, so there is nothing to export. Undo a cut first.");
    }

    private static IReadOnlyList<CaptionCue> BuildCaptions(
        ProjectStore store, string projectId, string takeId, IReadOnlyList<RenderSegment> segments, ExportOptions options, List<string> warnings)
    {
        if (options.Captions == CaptionMode.Off)
        {
            return [];
        }

        if (store.LoadTranscript(projectId, takeId) is { } transcript)
        {
            return CaptionBuilder.Build(transcript, segments);
        }

        warnings.Add("No captions: this take has not been transcribed yet.");
        return [];
    }

    /// <summary>The project's brand kit; a logo that has moved is a warning, not a failed export.</summary>
    private static BrandKit? UsableBrandKit(ProjectStore store, Project project, List<string> warnings)
    {
        var kit = project.BrandKitId is { } id ? store.LoadBrandKit(project.Id, id) : null;
        if (kit?.LogoPath is { Length: > 0 } logo && !File.Exists(logo))
        {
            warnings.Add($"The brand kit logo was not found and is left out: {logo}");
            kit.LogoPath = null;
        }

        return kit;
    }

    private static string? FindCamera(ProjectStore store, string projectId, TakeMeta take)
    {
        if (string.IsNullOrEmpty(take.CameraFile))
        {
            return null;
        }

        var path = Path.Combine(store.TakeDirectory(projectId, take.Id), take.CameraFile);
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// The chapters an export of this take would embed, in output time (after cuts and speed-ups),
    /// including the implicit "Start" chapter at 0. Used by <c>clapper chapters</c> so what the user
    /// sees is exactly what lands in the file.
    /// </summary>
    public static IReadOnlyList<(double At, string Title)> PreviewChapters(ProjectStore store, string projectId, string takeId)
    {
        var take = store.LoadTake(projectId, takeId)
            ?? throw new InvalidOperationException($"Take '{takeId}' not found in project '{projectId}'.");

        var plan = store.LoadPlan(projectId);
        var segments = TimelineCompiler.Compile(takeId, take.DurationSeconds, plan);

        return TimelineCompiler.MapChaptersToOutput(
            segments,
            TimelineCompiler.CompileChapters(plan.Where(p => p.TakeId == takeId)));
    }

    /// <summary>Absolute path of the take's video file, verified to exist.</summary>
    public static string ResolveVideoPath(ProjectStore store, Project project, TakeMeta take)
    {
        if (string.IsNullOrEmpty(take.VideoFile))
        {
            throw new InvalidOperationException($"Take '{take.Id}' has no recorded video file.");
        }

        var videoPath = Path.IsPathRooted(take.VideoFile)
            ? take.VideoFile
            : Path.Combine(store.TakeDirectory(project.Id, take.Id), take.VideoFile);

        if (!File.Exists(videoPath))
        {
            throw new InvalidOperationException($"Video file not found: {videoPath}");
        }

        return videoPath;
    }

    private static string? EmbedChapters(FfmpegExporter exporter, string videoPath, IReadOnlyList<(double At, string Title)> chapters, double durationSeconds)
    {
        var chaptersPath = Path.Combine(Path.GetTempPath(), $"clapper-chapters-{Guid.NewGuid():N}.txt");
        try
        {
            ChapterFile.Write(chaptersPath, chapters, durationSeconds);
            var mux = exporter.MuxChapters(videoPath, chaptersPath, videoPath);
            return mux.Success
                ? null
                : $"Chapters could not be embedded (ffmpeg exit {mux.ExitCode}); the video is fine, the chapter list was skipped.";
        }
        catch (Exception ex)
        {
            return $"Chapters could not be embedded ({ex.Message}); the video is fine, the chapter list was skipped.";
        }
        finally
        {
            if (File.Exists(chaptersPath))
            {
                File.Delete(chaptersPath);
            }
        }
    }

    private static string ExplainFailure(ProcessResult result)
    {
        if (result.TimedOut)
        {
            return "ffmpeg took too long and was stopped.";
        }

        var missingFilter = Regex.Match(result.StdErr, "No such filter: '(\\w+)'");
        return missingFilter.Success
            ? $"This ffmpeg was built without '{missingFilter.Groups[1].Value}', which titles and burned-in captions need. Get a complete one with: {ToolLocator.FfmpegInstallCommand}"
            : $"ffmpeg failed (exit {result.ExitCode}): {LastLines(result.StdErr)}";
    }

    /// <summary>ffmpeg explains itself at the end of its output, after pages of stream information.</summary>
    private static string LastLines(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(' ', lines.TakeLast(4));
    }
}
