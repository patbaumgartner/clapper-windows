using System.Text.RegularExpressions;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;
using PatBaumgartner.Clapper.Core.Runtime;
using PatBaumgartner.Clapper.Core.Storage;

namespace PatBaumgartner.Clapper.Core.Export;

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
        var project = RequireProject(store, projectId);
        var source = Open(store, project, RequireTake(store, projectId, takeId));
        if (source.Segments.Count == 0)
        {
            throw new InvalidOperationException("The accepted cuts remove the whole take, so there is nothing to export. Undo a cut first.");
        }

        var chapters = TimelineCompiler.MapChaptersToOutput(source.Segments, source.Chapters);
        outputPath = ResolveOutputPath(store, projectId, outputPath, profile.Id, profile);

        var warnings = new List<string>();
        var brandKit = UsableBrandKit(store, project, warnings);
        var cues = BuildCaptions(store, projectId, source, options, warnings);

        var result = Render(store, projectId, source, cues, brandKit, profile, outputPath, isPart: false, options, progress, cancellationToken);
        if (!result.Success)
        {
            return new ExportResult(false, null, source.Segments.Count, 0, warnings, ExplainFailure(result));
        }

        WriteCaptionFile(outputPath, options.Captions, cues);

        if (chapters.Count > 0 && !profile.IsGif)
        {
            var muxWarning = EmbedChapters(_exporter, outputPath, chapters, source.Duration);
            if (muxWarning is not null)
            {
                warnings.Add(muxWarning);
            }
        }

        MarkExported(store, projectId, source.Take);
        return new ExportResult(true, outputPath, source.Segments.Count, Math.Round(source.Duration, 3), warnings, null);
    }

    /// <summary>
    /// Exports several takes into one video, each with its own accepted edits. Every take is rendered
    /// the way <see cref="Export"/> does it, then the pieces are put behind each other.
    /// </summary>
    /// <param name="takeIds">The takes in the order they appear, or null for all of them as they were recorded.</param>
    public ExportResult ExportJoined(
        ProjectStore store,
        string projectId,
        IReadOnlyList<string>? takeIds,
        ExportProfile profile,
        string? outputPath = null,
        ExportOptions? options = null,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        options ??= ExportOptions.Default;
        var project = RequireProject(store, projectId);
        var warnings = new List<string>();
        var sources = OpenAll(store, project, takeIds, warnings);

        outputPath = ResolveOutputPath(store, projectId, outputPath, $"joined-{profile.Id}", profile);
        var brandKit = UsableBrandKit(store, project, warnings);
        var segmentCount = sources.Sum(s => s.Segments.Count);

        // Next to the finished file, because the pieces together are at least as large as it is.
        var folder = Path.Combine(Path.GetDirectoryName(outputPath)!, $".takes-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var parts = new List<JoinPart>();
            var spans = new List<TakeSpan>();
            var total = sources.Sum(s => s.Duration);
            var finished = 0.0;
            foreach (var source in sources)
            {
                var cues = BuildCaptions(store, projectId, source, options, warnings);
                var path = Path.Combine(folder, $"{parts.Count + 1}.mov");
                var result = Render(store, projectId, source, cues, brandKit, profile, path, isPart: true, options,
                    Share(progress, finished / total * RenderShare, source.Duration / total * RenderShare), cancellationToken);
                if (!result.Success)
                {
                    return new ExportResult(false, null, segmentCount, 0, warnings, $"Take '{source.Take.Title}': {ExplainFailure(result)}");
                }

                // The real length, not the planned one: an error of a frame per take would add up.
                var rendered = _exporter.Probe(path);
                var duration = TakeJoin.WholeFrames(rendered.DurationSeconds ?? source.Duration, profile.Framerate);
                parts.Add(new JoinPart(path, duration, rendered.Channels));
                spans.Add(new TakeSpan(source.Take.Title, duration, source.Segments, source.Chapters, cues));
                finished += source.Duration;
            }

            var joined = _exporter.Join(parts, TakeJoin.Chapters(spans), profile, outputPath,
                Share(progress, RenderShare, 1 - RenderShare), cancellationToken);
            if (!joined.Success)
            {
                return new ExportResult(false, null, segmentCount, 0, warnings, ExplainFailure(joined));
            }

            WriteCaptionFile(outputPath, options.Captions, TakeJoin.Captions(spans));
            foreach (var source in sources)
            {
                MarkExported(store, projectId, source.Take);
            }

            return new ExportResult(true, outputPath, segmentCount, Math.Round(parts.Sum(p => p.Duration), 3), warnings, null);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Rendering takes nearly all the time; joining copies the picture.</summary>
    private const double RenderShare = 0.95;

    /// <summary>A take with everything its export needs.</summary>
    private sealed record TakeSource(
        TakeMeta Take, string VideoPath, VideoInfo Video, IReadOnlyList<EditProposal> Plan, IReadOnlyList<RenderSegment> Segments)
    {
        public double Duration => Segments.Sum(s => s.OutputDuration);

        public IReadOnlyList<(double At, string Title)> Chapters => TimelineCompiler.CompileChapters(Plan);
    }

    private TakeSource Open(ProjectStore store, Project project, TakeMeta take)
    {
        var videoPath = ResolveVideoPath(store, project, take);
        var video = _exporter.Probe(videoPath);
        if (video.Width == 0 || video.Height == 0)
        {
            throw new InvalidOperationException($"'{videoPath}' has no picture to export.");
        }

        var plan = store.LoadPlan(project.Id).Where(p => p.TakeId == take.Id).ToList();
        return new TakeSource(take, videoPath, video, plan,
            TimelineCompiler.Compile(take.Id, video.DurationSeconds ?? take.DurationSeconds, plan));
    }

    /// <summary>The takes of a joined video. One that has nothing to show is left out, and said so.</summary>
    private List<TakeSource> OpenAll(ProjectStore store, Project project, IReadOnlyList<string>? takeIds, List<string> warnings)
    {
        var sources = new List<TakeSource>();
        foreach (var take in SelectTakes(store, project.Id, takeIds))
        {
            // Asking for a take by name that has no video is a mistake; "all of them" means those there are.
            if (takeIds is null && string.IsNullOrEmpty(take.VideoFile))
            {
                warnings.Add($"Take '{take.Title}' has no video and is left out.");
                continue;
            }

            var source = Open(store, project, take);
            if (source.Segments.Count == 0)
            {
                warnings.Add($"Take '{take.Title}' is left out: its accepted cuts remove all of it.");
                continue;
            }

            sources.Add(source);
        }

        return sources.Count > 0
            ? sources
            : throw new InvalidOperationException("None of these takes has anything left to export. Record a take, or undo a cut first.");
    }

    /// <summary>Finds takes by id and keeps the given order; null means all, as they were recorded.</summary>
    private static IReadOnlyList<TakeMeta> SelectTakes(ProjectStore store, string projectId, IReadOnlyList<string>? takeIds)
    {
        if (takeIds is null)
        {
            return store.ListTakes(projectId);
        }

        if (takeIds.Count == 0)
        {
            throw new InvalidOperationException("Name at least one take.");
        }

        return takeIds.GroupBy(id => id, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice
            ? throw new InvalidOperationException($"Take '{twice.Key}' is listed twice.")
            : takeIds.Select(id => RequireTake(store, projectId, id)).ToList();
    }

    private static Project RequireProject(ProjectStore store, string projectId) =>
        store.LoadProject(projectId) ?? throw new InvalidOperationException($"Project '{projectId}' not found.");

    private static TakeMeta RequireTake(ProjectStore store, string projectId, string takeId) =>
        store.LoadTake(projectId, takeId)
            ?? throw new InvalidOperationException($"Take '{takeId}' not found in project '{projectId}'.");

    private ProcessResult Render(
        ProjectStore store, string projectId, TakeSource source, IReadOnlyList<CaptionCue> cues, BrandKit? brandKit,
        ExportProfile profile, string outputPath, bool isPart, ExportOptions options, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var burnPath = options.Captions == CaptionMode.Burn && cues.Count > 0
            ? Path.Combine(Path.GetTempPath(), $"clapper-captions-{Guid.NewGuid():N}.srt")
            : null;

        try
        {
            if (burnPath is not null)
            {
                File.WriteAllText(burnPath, CaptionBuilder.ToSrt(cues));
            }

            return _exporter.Export(new RenderRequest
            {
                InputPath = source.VideoPath,
                Segments = source.Segments,
                Profile = profile,
                OutputPath = outputPath,
                SourceWidth = source.Video.Width,
                SourceHeight = source.Video.Height,
                SourceColorSpace = source.Video.ColorSpace,
                HasAudio = source.Video.HasAudio,
                AudioChannels = source.Video.Channels,
                Titles = source.Plan.Where(p => p.Kind == EditKind.Title).ToList(),
                BrandKit = brandKit,
                CameraPath = options.Camera == CameraPosition.Off ? null : FindCamera(store, projectId, source.Take),
                CameraEdits = source.Plan.Where(p => p.Kind == EditKind.Camera).ToList(),
                BurnCaptionsPath = burnPath,
                Options = options,
                IsPart = isPart,
            }, progress, cancellationToken);
        }
        finally
        {
            if (burnPath is not null)
            {
                File.Delete(burnPath);
            }
        }
    }

    private static void MarkExported(ProjectStore store, string projectId, TakeMeta take)
    {
        take.Status = TakeStatus.Exported;
        store.SaveTake(projectId, take);
    }

    /// <summary>The path asked for, or a new, timestamped one in the project's exports folder.</summary>
    private static string ResolveOutputPath(ProjectStore store, string projectId, string? outputPath, string name, ExportProfile profile)
    {
        if (outputPath is null)
        {
            var stem = Path.Combine(store.ExportsDirectory(projectId), $"{DateTimeOffset.Now:yyyyMMdd-HHmmss}-{name}");
            outputPath = $"{stem}.{profile.Format}";
            for (var i = 2; File.Exists(outputPath); i++)
            {
                outputPath = $"{stem}-{i}.{profile.Format}";
            }
        }

        outputPath = Path.GetFullPath(outputPath);
        RequireExtension(outputPath, profile.Format);

        var takes = Path.GetFullPath(store.TakesDirectory(projectId)) + Path.DirectorySeparatorChar;
        return outputPath.StartsWith(takes, StringComparison.OrdinalIgnoreCase)
            ? throw new InvalidOperationException($"The output file cannot be in the folder of the recordings: {outputPath}")
            : outputPath;
    }

    /// <summary>Progress of one step as a part of the whole.</summary>
    private static IProgress<double>? Share(IProgress<double>? progress, double start, double share) =>
        progress is null ? null : new PartialProgress(progress, start, share);

    private sealed class PartialProgress(IProgress<double> whole, double start, double share) : IProgress<double>
    {
        public void Report(double value) => whole.Report(start + value * share);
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

    private static IReadOnlyList<CaptionCue> BuildCaptions(
        ProjectStore store, string projectId, TakeSource source, ExportOptions options, List<string> warnings)
    {
        if (options.Captions == CaptionMode.Off)
        {
            return [];
        }

        if (store.LoadTranscript(projectId, source.Take.Id) is { } transcript)
        {
            return CaptionBuilder.Build(transcript, source.Segments);
        }

        warnings.Add($"No captions for '{source.Take.Title}': this take has not been transcribed yet.");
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

    /// <summary>The chapters <see cref="ExportJoined"/> would embed for the same takes.</summary>
    public static IReadOnlyList<(double At, string Title)> PreviewJoinedChapters(ProjectStore store, string projectId, IReadOnlyList<string>? takeIds)
    {
        var spans = new List<TakeSpan>();
        foreach (var take in SelectTakes(store, projectId, takeIds))
        {
            if (takeIds is null && string.IsNullOrEmpty(take.VideoFile))
            {
                continue;
            }

            var plan = store.LoadPlan(projectId).Where(p => p.TakeId == take.Id).ToList();
            var segments = TimelineCompiler.Compile(take.Id, take.DurationSeconds, plan);
            if (segments.Count > 0)
            {
                spans.Add(new TakeSpan(take.Title, segments.Sum(s => s.OutputDuration), segments, TimelineCompiler.CompileChapters(plan), []));
            }
        }

        return TakeJoin.Chapters(spans);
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
