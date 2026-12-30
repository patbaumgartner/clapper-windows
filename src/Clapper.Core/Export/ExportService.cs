using Clapper.Core.Domain;
using Clapper.Core.Editing;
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
    /// video file cannot be resolved; returns <see cref="ExportResult.Success"/> = false when
    /// rendering itself fails.
    /// </summary>
    public ExportResult Export(
        ProjectStore store,
        string projectId,
        string takeId,
        ExportProfile profile,
        string? outputPath = null,
        TimeSpan? timeout = null)
    {
        var project = store.LoadProject(projectId)
            ?? throw new InvalidOperationException($"Project '{projectId}' not found.");
        var take = store.LoadTake(projectId, takeId)
            ?? throw new InvalidOperationException($"Take '{takeId}' not found in project '{projectId}'.");

        var videoPath = ResolveVideoPath(store, project, take);

        var brandKit = project.BrandKitId is { } brandKitId ? store.LoadBrandKit(projectId, brandKitId) : null;

        var source = _exporter.Probe(videoPath);

        var plan = store.LoadPlan(projectId);
        var segments = TimelineCompiler.Compile(takeId, take.DurationSeconds, plan);
        if (segments.Count == 0)
        {
            // No accepted edits: re-encode the whole take so the profile still applies.
            segments = [new RenderSegment(takeId, 0, source.DurationSeconds ?? take.DurationSeconds, 1.0, null, null)];
        }

        var titles = plan.Where(p => p.TakeId == takeId && p.Kind == EditKind.Title).ToList();
        var chapters = TimelineCompiler.MapChaptersToOutput(
            segments,
            TimelineCompiler.CompileChapters(plan.Where(p => p.TakeId == takeId)));

        outputPath ??= Path.Combine(
            store.ExportsDirectory(projectId),
            $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{profile.Id}.mp4");

        var warnings = new List<string>();

        var result = _exporter.Export(videoPath, segments, profile, outputPath, source, timeout, titles, brandKit);
        if (!result.Success)
        {
            return new ExportResult(false, null, segments.Count, 0, warnings,
                $"ffmpeg failed (exit {result.ExitCode}): {Trim(result.StdErr)}");
        }

        if (chapters.Count > 0)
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
        if (segments.Count == 0)
        {
            segments = [new RenderSegment(takeId, 0, take.DurationSeconds, 1.0, null, null)];
        }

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

    private static string Trim(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length <= 400 ? trimmed : trimmed[..400] + "...";
    }
}