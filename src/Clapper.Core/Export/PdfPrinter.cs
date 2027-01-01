using PatBaumgartner.Clapper.Core.Runtime;

namespace PatBaumgartner.Clapper.Core.Export;

/// <summary>
/// Turns a page into a PDF with the browser that is there already: Edge is part of Windows. It runs
/// without a window and with a profile of its own, so it neither sees nor changes that of the user.
/// </summary>
public sealed class PdfPrinter(IProcessRunner runner, string? browser)
{
    private static readonly string[] MacBrowsers =
    [
        "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
        "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge",
        "/Applications/Chromium.app/Contents/MacOS/Chromium",
    ];

    private static readonly string[] LinuxBrowsers = ["google-chrome", "chromium", "chromium-browser", "microsoft-edge"];

    /// <summary>With the browser of this computer, if it has one.</summary>
    public PdfPrinter(IProcessRunner runner) : this(runner, FindBrowser())
    {
    }

    public bool IsAvailable => browser is not null;

    /// <summary>Writes the PDF, or says why not.</summary>
    public string? Print(string html, string outputPath, CancellationToken cancellationToken = default)
    {
        if (browser is null)
        {
            return "A PDF needs Microsoft Edge, Chrome or Chromium.";
        }

        var folder = Directory.CreateTempSubdirectory("clapper-pdf-").FullName;
        try
        {
            var (page, pdf) = (Path.Combine(folder, "page.html"), Path.Combine(folder, "page.pdf"));
            File.WriteAllText(page, html);
            var result = runner.Run(browser,
                ["--headless", "--disable-gpu", "--no-first-run", "--disable-extensions", "--disable-sync", "--disable-background-networking",
                    "--disable-component-update", $"--user-data-dir={Path.Combine(folder, "profile")}", "--no-pdf-header-footer", "--generate-pdf-document-outline",
                    $"--print-to-pdf={pdf}", new Uri(page).AbsoluteUri],
                timeout: TimeSpan.FromMinutes(2), cancellationToken: cancellationToken);
            if (!File.Exists(pdf) || new FileInfo(pdf).Length == 0)
            {
                return $"The browser could not write the PDF: {(result.TimedOut ? "it took too long" : ExportService.LastLines(result.StdErr))}";
            }

            File.Copy(pdf, outputPath, overwrite: true);
            return null;
        }
        finally
        {
            Delete(folder);
        }
    }

    /// <summary>The browser can hold on to its profile for a moment after it is done.</summary>
    private static void Delete(string folder)
    {
        for (var i = 0; ; i++)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (i == 20)
                {
                    return; // it is in the temporary folder, and the handout is done
                }

                Thread.Sleep(250);
            }
        }
    }

    private static string? FindBrowser()
    {
        if (OperatingSystem.IsWindows())
        {
            return new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.LocalApplicationData }
                .Select(Environment.GetFolderPath)
                .SelectMany(root => new[] { Path.Combine(root, "Microsoft", "Edge", "Application", "msedge.exe"), Path.Combine(root, "Google", "Chrome", "Application", "chrome.exe") })
                .FirstOrDefault(File.Exists);
        }

        return MacBrowsers.FirstOrDefault(File.Exists) ?? LinuxBrowsers.Select(ToolLocator.Find).FirstOrDefault(found => found is not null);
    }
}
