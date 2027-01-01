using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;
using PatBaumgartner.Clapper.Core.Runtime;
using PatBaumgartner.Clapper.Core.Storage;

namespace PatBaumgartner.Clapper.Core.Export;

/// <summary>A handout that was written.</summary>
public sealed record HandoutResult(string OutputPath, int SectionCount, IReadOnlyList<string> Warnings);

/// <summary>Writes the handout of one take, or of several that become one video.</summary>
public sealed class HandoutService(FfmpegExporter exporter, PdfPrinter? printer = null)
{
    private readonly PdfPrinter _printer = printer ?? new PdfPrinter(new ProcessRunner());

    private const int PictureWidth = 1280;

    /// <summary>The picture can be a few frames off; something hidden this close stays hidden.</summary>
    private const double Around = 0.5;

    private sealed record Page(HandoutSection Section, string VideoPath, IReadOnlyList<EditRegion> Hidden);

    /// <summary>Writes a PDF, or a web page when that is asked for or no browser can print one.</summary>
    /// <param name="takeIds">The takes in their order, or null for all of them as they were recorded.</param>
    public HandoutResult Write(
        ProjectStore store, string projectId, IReadOnlyList<string>? takeIds, string? outputPath = null,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var project = store.LoadProject(projectId) ?? throw new InvalidOperationException($"Project '{projectId}' not found.");
        var asksForPdf = string.Equals(Path.GetExtension(outputPath), ".pdf", StringComparison.OrdinalIgnoreCase);
        var asksForPage = string.Equals(Path.GetExtension(outputPath), ".html", StringComparison.OrdinalIgnoreCase);
        if (outputPath is not null && !asksForPdf && !asksForPage)
        {
            throw new InvalidOperationException($"The handout must end in .pdf or .html: {outputPath}");
        }

        var isPdf = asksForPdf || (outputPath is null && _printer.IsAvailable);
        outputPath = ExportService.ResolveOutputPath(store, projectId, outputPath, "handout", isPdf ? "pdf" : "html");

        var warnings = new List<string>();
        var pages = new List<Page>();
        var takes = ExportService.SelectTakes(store, projectId, takeIds).Where(t => takeIds is not null || !string.IsNullOrEmpty(t.VideoFile)).ToList();
        string? language = null;
        var offset = 0.0;
        foreach (var take in takes)
        {
            var transcript = store.LoadTranscript(projectId, take.Id);
            if (transcript is null)
            {
                warnings.Add($"Only pictures for '{take.Title}': this take has not been transcribed yet.");
            }

            language ??= transcript?.Language;
            var plan = store.LoadPlan(projectId).Where(p => p.TakeId == take.Id && p.Status == EditStatus.Accepted).ToList();
            var segments = TimelineCompiler.Compile(take.Id, take.DurationSeconds, plan);
            var video = ExportService.ResolveVideoPath(store, project, take);
            foreach (var section in Handout.Sections(transcript, segments, ChaptersOf(plan)))
            {
                var isNewTake = takes.Count > 1 && section.Title is null;
                pages.Add(new Page(
                    section with { At = offset + section.At, Title = isNewTake ? take.Title : section.Title },
                    video,
                    [.. plan.Where(p => p.Kind == EditKind.Blur && p.Region is not null
                            && p.Start <= section.PictureAt + Around && p.End >= section.PictureAt - Around)
                        .Select(p => p.Region!.Value)]));
            }

            offset += segments.Sum(s => s.OutputDuration);
        }

        if (pages.Count == 0)
        {
            throw new InvalidOperationException("There is nothing left to write down. Record a take, or undo a cut first.");
        }

        if (language is null)
        {
            throw new InvalidOperationException("A handout needs the spoken text. Turn speech into text first.");
        }

        var html = Handout.ToHtml(takes.Count == 1 ? takes[0].Title : project.Name, language,
            [.. pages.Select(p => p.Section)], TakePictures(pages, progress, cancellationToken));
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        if (isPdf && _printer.Print(html, outputPath, cancellationToken) is { } problem)
        {
            if (asksForPdf)
            {
                throw new InvalidOperationException(problem);
            }

            warnings.Add($"The handout is a web page. {problem}");
            outputPath = ExportService.ResolveOutputPath(store, projectId, null, "handout", "html");
            isPdf = false;
        }

        if (!isPdf)
        {
            File.WriteAllText(outputPath, html);
        }

        return new HandoutResult(outputPath, pages.Count, warnings);
    }

    private static List<(double, double, string)> ChaptersOf(IEnumerable<EditProposal> plan) =>
        [.. plan.Where(p => p.Kind == EditKind.Chapter && !string.IsNullOrWhiteSpace(p.Text)).OrderBy(p => p.Start).Select(p => (p.Start, p.End, p.Text!.Trim()))];

    private byte[]?[] TakePictures(List<Page> pages, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var sizes = pages.Select(p => p.VideoPath).Distinct().ToDictionary(path => path, exporter.Probe);
        var pictures = new byte[]?[pages.Count];
        var folder = Directory.CreateTempSubdirectory("clapper-handout-").FullName;
        var done = 0;
        try
        {
            Parallel.For(0, pages.Count, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken }, i =>
            {
                var page = pages[i];
                var file = Path.Combine(folder, $"{i}.jpg");
                var size = sizes[page.VideoPath];
                var result = exporter.ExtractPicture(page.VideoPath, page.Section.PictureAt, file, PictureWidth, page.Hidden, size.Width, size.Height, cancellationToken);
                if (!result.Success || !File.Exists(file))
                {
                    throw new InvalidOperationException($"The picture at {page.Section.PictureAt:0.0}s could not be taken: {ExportService.LastLines(result.StdErr)}");
                }

                pictures[i] = File.ReadAllBytes(file);
                progress?.Report((double)Interlocked.Increment(ref done) / pages.Count);
            });
        }
        catch (AggregateException ex) when (ex.InnerExceptions.OfType<InvalidOperationException>().FirstOrDefault() is { } first)
        {
            throw first;
        }
        finally
        {
            Directory.Delete(folder, recursive: true); // pictures of the screen must not stay behind
        }

        return pictures;
    }
}
