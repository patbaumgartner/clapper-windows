using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace PatBaumgartner.Clapper.Core.Setup;

/// <summary>The programs and files Clapper can fetch when the user asks for it.</summary>
public enum SetupPart
{
    /// <summary>ffmpeg and ffprobe: recording and export.</summary>
    Ffmpeg,

    /// <summary>whisper.cpp: speech to text.</summary>
    Whisper,

    /// <summary>The speech model whisper.cpp needs.</summary>
    Model,
}

/// <summary>
/// One pinned download. The checksum is part of the source code, so a file that was exchanged on the
/// server is refused. To update: change the URL, size and checksum together.
/// </summary>
/// <param name="Title">What the user reads while it downloads.</param>
/// <param name="Url">Where it comes from.</param>
/// <param name="Bytes">Size of the download.</param>
/// <param name="Sha256">Checksum in lowercase hex.</param>
/// <param name="Keep">File names to take out of the archive; null means the download is the file itself.</param>
public sealed record ToolDownload(string Title, Uri Url, long Bytes, string Sha256, Regex? Keep = null)
{
    private const string WhisperRelease = "https://github.com/ggml-org/whisper.cpp/releases/download/b5907/";

    /// <summary>The download for this computer, or null when a package manager has to do it.</summary>
    public static ToolDownload? For(SetupPart part) => For(
        part,
        OperatingSystem.IsWindows() ? OSPlatform.Windows : OperatingSystem.IsMacOS() ? OSPlatform.OSX : OSPlatform.Linux,
        RuntimeInformation.ProcessArchitecture);

    /// <summary>The download for a system. The processor is that of the running Clapper: its runtime files must fit whisper.</summary>
    public static ToolDownload? For(SetupPart part, OSPlatform system, Architecture processor)
    {
        var windows = system == OSPlatform.Windows;
        var linux = system == OSPlatform.Linux;
        return (part, processor) switch
        {
            // There is no stable ffmpeg build for Windows on ARM; Windows 11 runs this one there.
            (SetupPart.Ffmpeg, _) when windows => new("ffmpeg",
                new("https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip"),
                119_467_219, "b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd",
                new(@"^(ffmpeg\.exe|ffprobe\.exe|LICENSE)$")),

            (SetupPart.Whisper, Architecture.X64) when windows => Whisper("whisper-bin-x64.zip",
                9_168_428, "ecca07b277d943e9b9f4712856a144b857271a6b333104e511e1988e80db582b"),
            (SetupPart.Whisper, Architecture.Arm64) when windows => Whisper("whisper-bin-win-cpu-arm64.zip",
                4_379_517, "4e522946827dcbc517d3cd7ee8d6cfe760e8143076924ac8513622694aa3ccfd"),
            (SetupPart.Whisper, Architecture.X64) when linux => Whisper("whisper-bin-ubuntu-x64.tar.gz",
                10_413_708, "a6199027fe5b4239c84171d2bca4c0ff44ec86a515494d5a39b237b212d429bd"),
            (SetupPart.Whisper, Architecture.Arm64) when linux => Whisper("whisper-bin-ubuntu-arm64.tar.gz",
                4_623_550, "da2e86ac058e1db0281167355428665b82c0d92e4506d186a3894bec55ceefef"),

            (SetupPart.Model, _) => new("speech model",
                new("https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-small-q5_1.bin"),
                190_085_487, "ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb"),

            _ => null,
        };
    }

    private static ToolDownload Whisper(string file, long bytes, string sha256) =>
        new("whisper.cpp", new(WhisperRelease + file), bytes, sha256,
            new(@"^(whisper-cli(\.exe)?|(lib)?(whisper|ggml)[^/]*\.(dll|so)[.\d]*|libomp[^/]*\.dll|LICENSE)$"));
}
