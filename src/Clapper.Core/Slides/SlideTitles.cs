using System.Globalization;
using PatBaumgartner.Clapper.Core.Runtime;

namespace PatBaumgartner.Clapper.Core.Slides;

/// <summary>One line of text that was read from a picture. Top and height are shares of the height of the picture.</summary>
public sealed record ReadLine(double Top, double Height, string Text);

/// <summary>
/// Reads the title of a slide with the text recognition that is part of Windows 10 and 11. Nothing to
/// install, nothing leaves the PC. Elsewhere there is none, and slides are numbered.
/// </summary>
public static class SlideTitles
{
    /// <summary>A title stands in the upper part of the slide.</summary>
    private const double LowestTitle = 0.6;

    /// <summary>Lines this much smaller than the tallest can still be the title; letters like "g" make a line taller.</summary>
    private const double AboutAsTall = 0.8;

    private const int LongestTitle = 80;

    /// <summary>Windows PowerShell can use the text recognition without any library. Single quotes only: it is passed as an argument.</summary>
    private const string Script = """
        $ErrorActionPreference = 'Stop'
        [Console]::OutputEncoding = [Text.Encoding]::UTF8
        Add-Type -AssemblyName System.Runtime.WindowsRuntime
        $null = [Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType = WindowsRuntime]
        $null = [Windows.Storage.StorageFile, Windows.Storage, ContentType = WindowsRuntime]
        $null = [Windows.Graphics.Imaging.BitmapDecoder, Windows.Graphics, ContentType = WindowsRuntime]
        $asTask = @([WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
        function Wait-For($operation, $type) { $task = $asTask.MakeGenericMethod($type).Invoke($null, @($operation)); $task.Wait(); $task.Result }
        $engine = $null
        if ('LANGUAGE' -ne 'auto') { $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage([Windows.Globalization.Language, Windows.Globalization, ContentType = WindowsRuntime]::new('LANGUAGE')) }
        if (-not $engine) { $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages() }
        foreach ($file in Get-ChildItem -LiteralPath 'FOLDER' -Filter '*.png') {
            $item = Wait-For ([Windows.Storage.StorageFile]::GetFileFromPathAsync($file.FullName)) ([Windows.Storage.StorageFile])
            $stream = Wait-For ($item.OpenAsync([Windows.Storage.FileAccessMode]::Read)) ([Windows.Storage.Streams.IRandomAccessStream])
            $decoder = Wait-For ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
            $bitmap = Wait-For ($decoder.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
            foreach ($line in (Wait-For ($engine.RecognizeAsync($bitmap)) ([Windows.Media.Ocr.OcrResult])).Lines) {
                $top = ($line.Words | ForEach-Object { $_.BoundingRect.Y } | Measure-Object -Minimum).Minimum
                $height = ($line.Words | ForEach-Object { $_.BoundingRect.Height } | Measure-Object -Maximum).Maximum
                [string]::Join([char]9, @($file.BaseName, [int]$top, [int]$height, $decoder.PixelHeight, $line.Text))
            }
            $stream.Dispose()
        }
        """;

    /// <summary>The titles of the pictures in a folder, by file name without extension. Empty where nothing can be read.</summary>
    public static IReadOnlyDictionary<string, string> Read(IProcessRunner runner, string folder, string language, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new Dictionary<string, string>();
        }

        var script = Script
            .Replace("LANGUAGE", string.Concat(language.Where(c => char.IsAsciiLetter(c) || c == '-')), StringComparison.Ordinal)
            .Replace("FOLDER", folder.Replace("'", "''", StringComparison.Ordinal), StringComparison.Ordinal);
        var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        try
        {
            // Without recognition, or when it is switched off, slides are numbered. That is no reason to fail.
            return Parse(runner.Run(powershell, ["-NoProfile", "-NonInteractive", "-Command", script],
                timeout: TimeSpan.FromMinutes(5), cancellationToken: cancellationToken).StdOut);
        }
        catch (InvalidOperationException)
        {
            return new Dictionary<string, string>();
        }
    }

    internal static IReadOnlyDictionary<string, string> Parse(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r').Split('\t'))
            .Where(parts => parts.Length == 5 && double.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var height) && height > 0)
            .GroupBy(parts => parts[0], parts =>
            {
                var height = double.Parse(parts[3], CultureInfo.InvariantCulture);
                return new ReadLine(
                    double.Parse(parts[1], CultureInfo.InvariantCulture) / height,
                    double.Parse(parts[2], CultureInfo.InvariantCulture) / height,
                    parts[4]);
            })
            .Select(slide => (slide.Key, Title: Choose([.. slide])))
            .Where(slide => slide.Title is not null)
            .ToDictionary(slide => slide.Key, slide => slide.Title!, StringComparer.Ordinal);

    /// <summary>The title is the largest text in the upper part; of several as large, the first. Goes on over a second line.</summary>
    internal static string? Choose(IReadOnlyList<ReadLine> lines)
    {
        var candidates = lines
            .Where(l => l.Top < LowestTitle && l.Text.Count(char.IsLetter) >= 2)
            .OrderBy(l => l.Top)
            .ToList();
        if (candidates.Count == 0)
        {
            return null;
        }

        var tallest = candidates.Max(l => l.Height);
        var large = candidates.Where(l => l.Height >= tallest * AboutAsTall).ToList();
        var title = large[0].Text;
        if (large.Count > 1 && large[1].Top - large[0].Top is var step && step > large[0].Height * 0.8 && step < large[0].Height * 2)
        {
            title += " " + large[1].Text;
        }

        title = string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return title.Length <= LongestTitle ? title : title[..LongestTitle].TrimEnd() + "…";
    }
}
