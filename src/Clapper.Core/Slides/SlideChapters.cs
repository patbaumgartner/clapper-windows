using System.Globalization;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Export;
using PatBaumgartner.Clapper.Core.Runtime;
using PatBaumgartner.Clapper.Core.Storage;

namespace PatBaumgartner.Clapper.Core.Slides;

/// <summary>
/// Suggests a chapter for every slide of a take. It is not part of the rough cut, because in a coding
/// tutorial every other window would look like a slide.
/// </summary>
public sealed class SlideChapters(IProcessRunner runner, string? ffmpegPath = null)
{
    public const string IdPrefix = "slide-";

    private const int Width = 128;
    private const int Height = 72;
    private const int PicturesPerSecond = 2;

    /// <summary>A slide that was only passed gets no chapter. YouTube wants ten seconds for each, too.</summary>
    private const double ShortestChapter = 10;

    /// <summary>A chapter this close was set for the same slide.</summary>
    private const double SameMoment = 3;

    private readonly string _ffmpeg = ffmpegPath ?? ToolLocator.Ffmpeg;

    /// <summary>Looks through the take and saves the suggestions. Those of an earlier run that still wait are replaced.</summary>
    public IReadOnlyList<EditProposal> Suggest(ProjectStore store, string projectId, TakeMeta take, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var project = store.LoadProject(projectId) ?? throw new InvalidOperationException($"Project '{projectId}' not found.");
        var video = ExportService.ResolveVideoPath(store, project, take);
        var folder = Directory.CreateTempSubdirectory("clapper-slides-").FullName;
        try
        {
            var slides = Longer(Find(video, folder, take.DurationSeconds, progress, cancellationToken), take.DurationSeconds);
            var language = store.LoadTranscript(projectId, take.Id)?.Language ?? "auto";
            var titles = ReadTitles(video, folder, slides, language, cancellationToken);

            var others = store.ListProposals(projectId)
                .Where(p => p.TakeId == take.Id && p.Kind == EditKind.Chapter
                    && !(p.Status == EditStatus.Proposed && p.Id.StartsWith(IdPrefix, StringComparison.Ordinal)))
                .Select(p => p.Start)
                .ToList();
            var named = Name(slides, titles);
            var chapters = (named.Count > 1 ? named : []) // one slide for the whole take needs no chapter
                .Where(c => !others.Any(o => Math.Abs(o - c.At) < SameMoment))
                .Select(c => new EditProposal
                {
                    TakeId = take.Id,
                    Kind = EditKind.Chapter,
                    Start = c.At,
                    End = c.Until, // the handout takes its picture before this
                    Text = c.Title,
                    Reason = $"a new slide: {c.Title}",
                    ProposedBy = "slides",
                    Status = EditStatus.Proposed,
                });
            return store.ReplaceProposals(projectId, take.Id, chapters, IdPrefix);
        }
        finally
        {
            Directory.Delete(folder, recursive: true); // pictures of the screen must not stay behind
        }
    }

    private IReadOnlyList<double> Find(string video, string folder, double duration, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var file = Path.Combine(folder, "pictures.raw");
        var furthest = 0.0;
        var result = runner.Run(_ffmpeg,
            ["-y", "-hide_banner", "-nostats", "-progress", "pipe:1", "-i", video, "-an", "-sn",
                "-vf", $"fps={PicturesPerSecond},scale={Width}:{Height}:flags=area,format=gray", "-f", "rawvideo", file],
            timeout: TimeSpan.FromHours(2), onOutputLine: line => FfmpegExporter.ReportProgress(line, duration, progress, ref furthest), cancellationToken: cancellationToken);
        if (!result.Success)
        {
            var lines = result.StdErr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            throw new InvalidOperationException($"The slides could not be looked at (exit {result.ExitCode}): {string.Join(' ', lines.TakeLast(3))}");
        }

        progress?.Report(1);
        return SlideDetector.Find(ReadPictures(file), PicturesPerSecond);
    }

    private static IEnumerable<byte[]> ReadPictures(string file)
    {
        using var stream = File.OpenRead(file);
        while (true)
        {
            var picture = new byte[Width * Height];
            if (stream.ReadAtLeast(picture, picture.Length, throwOnEndOfStream: false) < picture.Length)
            {
                yield break;
            }

            yield return picture;
        }
    }

    /// <summary>
    /// The slides that were shown for a while, with when they begin and end. The first chapter is at the
    /// very beginning, even if the first slide was only passed.
    /// </summary>
    internal static IReadOnlyList<(double At, double Until)> Longer(IReadOnlyList<double> starts, double duration)
    {
        var slides = starts
            .Select((at, i) => (At: at, Until: i + 1 < starts.Count ? starts[i + 1] : duration))
            .Where(s => s.Until - s.At >= ShortestChapter)
            .ToList();
        if (slides.Count > 0)
        {
            slides[0] = (0, slides[0].Until);
        }

        return slides;
    }

    /// <summary>Titles of the slides in their order; null where none could be read.</summary>
    private IReadOnlyList<string?> ReadTitles(
        string video, string folder, IReadOnlyList<(double At, double Until)> slides, string language, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows() || slides.Count == 0)
        {
            return new string?[slides.Count];
        }

        // Shortly before the slide goes, when everything on it has appeared.
        var exporter = new FfmpegExporter(runner, _ffmpeg);
        Parallel.For(0, slides.Count, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken }, i =>
            exporter.ExtractFrame(video, Math.Max(slides[i].At, slides[i].Until - 1.5), Path.Combine(folder, $"{i:0000}.png")));
        var titles = SlideTitles.Read(runner, folder, language, cancellationToken);
        return [.. slides.Select((_, i) => titles.GetValueOrDefault(i.ToString("0000", CultureInfo.InvariantCulture)))];
    }

    /// <summary>A slide that goes on under the same title is the same chapter. Without a title it gets its number.</summary>
    internal static IReadOnlyList<(double At, double Until, string Title)> Name(IReadOnlyList<(double At, double Until)> slides, IReadOnlyList<string?> titles)
    {
        var chapters = new List<(double At, double Until, string Title)>();
        for (var i = 0; i < slides.Count; i++)
        {
            var title = titles[i] ?? string.Create(CultureInfo.InvariantCulture, $"Slide {i + 1}");
            if (chapters.Count == 0 || !string.Equals(chapters[^1].Title, title, StringComparison.OrdinalIgnoreCase))
            {
                chapters.Add((Math.Round(slides[i].At, 2), Math.Round(slides[i].Until, 2), title));
            }
            else
            {
                chapters[^1] = chapters[^1] with { Until = Math.Round(slides[i].Until, 2) };
            }
        }

        return chapters;
    }
}
