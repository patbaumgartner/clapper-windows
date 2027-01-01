using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using PatBaumgartner.Clapper.Core.Setup;
using Xunit;

namespace PatBaumgartner.Clapper.Core.Tests;

/// <summary>Downloads from a made-up server into a temp folder. The real downloads run in the packaging workflow.</summary>
public sealed class ToolInstallerTests : IDisposable
{
    private readonly string _tools = Directory.CreateTempSubdirectory("clapper-tools-").FullName;

    public void Dispose() => Directory.Delete(_tools, recursive: true);

    private static byte[] Zip(params (string Name, string Content)[] files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(content);
            }
        }

        return stream.ToArray();
    }

    private static ToolDownload Describe(byte[] content, string file = "tool.zip", string? sha256 = null) => new(
        "tool", new Uri($"https://example.test/{file}"), content.Length,
        sha256 ?? Convert.ToHexStringLower(SHA256.HashData(content)),
        file.EndsWith(".zip", StringComparison.Ordinal) ? new Regex(@"^whisper-cli\.exe$|\.dll$") : null);

    private ToolInstaller Installer(Func<HttpResponseMessage> answer) => new(_tools, new FakeServer(answer));

    private static HttpResponseMessage Ok(byte[] content) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };

    [Fact]
    public void Only_the_wanted_files_are_taken_and_none_can_leave_the_folder()
    {
        var zip = Zip(("Release/whisper-cli.exe", "new"), ("Release/whisper-server.exe", "no"), ("../../evil.dll", "kept inside"));

        Installer(() => Ok(zip)).Install(SetupPart.Whisper, Describe(zip), null, default);

        Assert.Equal(["evil.dll", "whisper-cli.exe"], Directory.GetFiles(Path.Combine(_tools, "whisper")).Select(Path.GetFileName).Order());
        Assert.Equal(["whisper"], Directory.GetFileSystemEntries(_tools).Select(Path.GetFileName));
    }

    [Fact]
    public void A_single_file_is_saved_under_its_own_name_and_progress_reaches_the_end()
    {
        var model = Encoding.UTF8.GetBytes(new string('m', 300_000));
        var seen = new List<double>();

        Installer(() => Ok(model)).Install(SetupPart.Model, Describe(model, "ggml-tiny.bin"), new Recorder(seen), default);

        Assert.Equal(model, File.ReadAllBytes(Path.Combine(_tools, "models", "ggml-tiny.bin")));
        Assert.Equal(seen.Order(), seen);
        Assert.Equal(1, seen[^1]);
    }

    [Fact]
    public void A_file_with_the_wrong_checksum_is_refused_and_the_old_copy_stays()
    {
        var good = Zip(("whisper-cli.exe", "old"));
        var bad = Zip(("whisper-cli.exe", "exchanged"));
        Installer(() => Ok(good)).Install(SetupPart.Whisper, Describe(good), null, default);

        var error = Assert.Throws<InvalidOperationException>(() => Installer(() => Ok(bad))
            .Install(SetupPart.Whisper, Describe(bad, sha256: new string('0', 64)), null, default));

        Assert.Contains("not installed", error.Message);
        Assert.Equal("old", File.ReadAllText(Path.Combine(_tools, "whisper", "whisper-cli.exe")));
        Assert.Equal(["whisper"], Directory.GetFileSystemEntries(_tools).Select(Path.GetFileName));
    }

    [Fact]
    public void Without_a_connection_the_message_says_so_and_nothing_stays_behind()
    {
        var zip = Zip(("whisper-cli.exe", "x"));

        var error = Assert.Throws<InvalidOperationException>(() => Installer(() => throw new HttpRequestException("no route"))
            .Install(SetupPart.Whisper, Describe(zip), null, default));

        Assert.Contains("internet connection", error.Message);
        Assert.Empty(Directory.GetFileSystemEntries(_tools));
    }

    [Fact]
    public void Canceling_half_way_leaves_nothing_behind()
    {
        var model = new byte[2_000_000];
        using var cancellation = new CancellationTokenSource();

        Assert.ThrowsAny<OperationCanceledException>(() => Installer(() => Ok(model))
            .Install(SetupPart.Model, Describe(model, "ggml-tiny.bin"), new Canceler(cancellation), cancellation.Token));

        Assert.Empty(Directory.GetFileSystemEntries(_tools));
    }

    [Fact]
    public void Every_system_gets_a_pinned_download_or_a_hint()
    {
        OSPlatform[] systems = [OSPlatform.Windows, OSPlatform.Linux, OSPlatform.OSX];
        foreach (var system in systems)
        {
            foreach (var processor in new[] { Architecture.X64, Architecture.Arm64 })
            {
                foreach (var part in Enum.GetValues<SetupPart>())
                {
                    var download = ToolDownload.For(part, system, processor);
                    Assert.Equal(system == OSPlatform.Windows || part == SetupPart.Model || (part == SetupPart.Whisper && system == OSPlatform.Linux), download is not null);
                    if (download is not null)
                    {
                        Assert.Equal("https", download.Url.Scheme);
                        Assert.Matches("^[0-9a-f]{64}$", download.Sha256);
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData("whisper-cli.exe", true)]
    [InlineData("ggml-cpu-haswell.dll", true)]
    [InlineData("libomp140.aarch64.dll", true)]
    [InlineData("libwhisper.so.1.9.6", true)]
    [InlineData("libggml-base.so.1", true)]
    [InlineData("whisper-server.exe", false)]
    [InlineData("SDL2.dll", false)]
    [InlineData("whisper-cli", true)]
    public void Of_whisper_only_what_it_needs_is_kept(string file, bool kept) =>
        Assert.Equal(kept, ToolDownload.For(SetupPart.Whisper, OSPlatform.Windows, Architecture.X64)!.Keep!.IsMatch(file));

    private sealed class FakeServer(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(answer());
    }

    private sealed class Recorder(List<double> seen) : IProgress<SetupProgress>
    {
        public void Report(SetupProgress value) => seen.Add(value.Share);
    }

    private sealed class Canceler(CancellationTokenSource cancellation) : IProgress<SetupProgress>
    {
        public void Report(SetupProgress value) => cancellation.Cancel();
    }
}
