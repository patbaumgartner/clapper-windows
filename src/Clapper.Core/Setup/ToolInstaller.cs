using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using PatBaumgartner.Clapper.Core.Runtime;
using PatBaumgartner.Clapper.Core.Transcription;

namespace PatBaumgartner.Clapper.Core.Setup;

/// <summary>How far a download is.</summary>
public readonly record struct SetupProgress(string Title, double Share, long Bytes);

/// <summary>
/// Fetches ffmpeg, whisper.cpp and a speech model into one folder, without administrator rights. This is the only
/// code in Clapper that uses the network, and it runs only when the user asks for it. The command line, the app and
/// the Windows installer all use it.
/// </summary>
public sealed class ToolInstaller(string? directory = null, HttpMessageHandler? network = null)
{
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(60);

    private readonly string _directory = directory ?? ToolLocator.ToolsDirectory;

    /// <summary>True when the part is ready to use, no matter who installed it.</summary>
    public static bool IsInstalled(SetupPart part) => part switch
    {
        SetupPart.Ffmpeg => File.Exists(ToolLocator.Ffmpeg) && File.Exists(ToolLocator.Ffprobe),
        SetupPart.Whisper => ToolLocator.Whisper is not null,
        _ => TranscriptionService.TryFindModel() is not null,
    };

    /// <summary>How to get a part that has no download for this system.</summary>
    public static string Hint(SetupPart part) => part switch
    {
        SetupPart.Ffmpeg => $"Install it with: {ToolLocator.FfmpegInstallCommand}",
        SetupPart.Whisper => ToolLocator.WhisperInstallHint,
        _ => $"Put a ggml model into {TranscriptionService.ModelDirectory}",
    };

    /// <summary>Downloads, checks and unpacks a part. Until everything is in place, an older copy stays usable.</summary>
    public void Install(SetupPart part, IProgress<SetupProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var download = ToolDownload.For(part) ?? throw new InvalidOperationException(Hint(part));
        Install(part, download, progress, cancellationToken);
        if (part == SetupPart.Whisper)
        {
            AddRuntime(Path.Combine(_directory, FolderOf(part)));
            CheckThatWhisperStarts(cancellationToken);
        }
    }

    internal void Install(SetupPart part, ToolDownload download, IProgress<SetupProgress>? progress, CancellationToken cancellationToken)
    {
        var target = Path.Combine(_directory, FolderOf(part));
        var work = Path.Combine(_directory, $".new-{Guid.NewGuid():N}");
        Directory.CreateDirectory(work);
        try
        {
            var file = Path.Combine(work, Path.GetFileName(download.Url.LocalPath));
            DownloadAsync(download, file, progress, cancellationToken).GetAwaiter().GetResult();
            if (download.Keep is not null)
            {
                Unpack(file, work, download);
                File.Delete(file);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(target))
            {
                Directory.Delete(target, recursive: true);
            }

            Directory.Move(work, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"{download.Title} could not be saved in {_directory}: {ex.Message}", ex);
        }
        finally
        {
            if (Directory.Exists(work))
            {
                Directory.Delete(work, recursive: true);
            }
        }
    }

    private static string FolderOf(SetupPart part) => part switch
    {
        SetupPart.Ffmpeg => "ffmpeg",
        SetupPart.Whisper => "whisper",
        _ => "models",
    };

    private async Task DownloadAsync(ToolDownload download, string file, IProgress<SetupProgress>? progress, CancellationToken cancellationToken)
    {
        using var client = network is null ? new HttpClient() : new HttpClient(network, disposeHandler: false);
        client.Timeout = Timeout.InfiniteTimeSpan; // large files take as long as they take; only silence is an error
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Clapper");

        using var silence = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        silence.CancelAfter(Silence);
        try
        {
            using var response = await client.GetAsync(download.Url, HttpCompletionOption.ResponseHeadersRead, silence.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var source = await response.Content.ReadAsStreamAsync(silence.Token).ConfigureAwait(false);
            await using (var target = File.Create(file))
            {
                var buffer = new byte[128 * 1024];
                long done = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, silence.Token).ConfigureAwait(false)) > 0)
                {
                    silence.CancelAfter(Silence);
                    hash.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), silence.Token).ConfigureAwait(false);
                    done += read;
                    if (done > download.Bytes)
                    {
                        break; // not our file; the checksum says so below
                    }

                    progress?.Report(new SetupProgress(download.Title, (double)done / download.Bytes, download.Bytes));
                }
            }

            if (Convert.ToHexStringLower(hash.GetHashAndReset()) != download.Sha256)
            {
                throw new InvalidOperationException(
                    $"The download of {download.Title} is incomplete or not the expected file, so it was not installed. Please try again.");
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or HttpIOException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new InvalidOperationException(
                $"{download.Title} could not be downloaded from {download.Url.Host}. Check your internet connection and try again.", ex);
        }
    }

    /// <summary>Takes the wanted files out of the archive. Folders are dropped, so no entry can end up elsewhere.</summary>
    private static void Unpack(string archive, string target, ToolDownload download)
    {
        if (archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(archive);
            foreach (var entry in zip.Entries.Where(e => download.Keep!.IsMatch(e.Name)))
            {
                entry.ExtractToFile(Path.Combine(target, entry.Name), overwrite: true);
            }

            return;
        }

        using var compressed = new GZipStream(File.OpenRead(archive), CompressionMode.Decompress);
        using var tar = new TarReader(compressed);
        while (tar.GetNextEntry() is { } entry)
        {
            var name = Path.GetFileName(entry.Name);
            if (!download.Keep!.IsMatch(name))
            {
                continue;
            }

            if (entry.EntryType == TarEntryType.SymbolicLink)
            {
                File.CreateSymbolicLink(Path.Combine(target, name), Path.GetFileName(entry.LinkName));
            }
            else if (entry.DataStream is not null)
            {
                entry.ExtractToFile(Path.Combine(target, name), overwrite: true);
            }
        }
    }

    /// <summary>whisper needs Microsoft's C++ runtime, which a fresh Windows does not have. Our downloads bring it along.</summary>
    private static void AddRuntime(string whisper)
    {
        string[] places = [Path.Combine(AppContext.BaseDirectory, "runtime"), Path.Combine(AppContext.BaseDirectory, "..", "runtime")];
        if (!OperatingSystem.IsWindows() || places.FirstOrDefault(Directory.Exists) is not { } runtime)
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(runtime, "*.dll"))
        {
            File.Copy(file, Path.Combine(whisper, Path.GetFileName(file)), overwrite: true);
        }
    }

    private void CheckThatWhisperStarts(CancellationToken cancellationToken)
    {
        var whisper = Path.Combine(_directory, FolderOf(SetupPart.Whisper), OperatingSystem.IsWindows() ? "whisper-cli.exe" : "whisper-cli");
        var result = new ProcessRunner().Run(whisper, ["--help"], timeout: TimeSpan.FromSeconds(30), cancellationToken: cancellationToken);
        if (!result.Success)
        {
            throw new InvalidOperationException(OperatingSystem.IsWindows()
                ? "whisper.cpp is installed but does not start. It may need Microsoft's C++ runtime: winget install Microsoft.VCRedist.2015+.x64"
                : $"whisper.cpp is installed but does not start on this system: {result.StdErr.Trim()}");
        }
    }
}
