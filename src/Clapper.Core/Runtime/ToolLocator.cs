namespace Clapper.Core.Runtime;

/// <summary>
/// Finds the external tools Clapper drives. PATH comes first; the usual package-manager folders
/// come next, because a desktop app started before "winget install" still has the old PATH.
/// </summary>
public static class ToolLocator
{
    /// <summary>The ffmpeg to use: <c>CLAPPER_FFMPEG</c>, PATH, or a known install folder.</summary>
    public static string Ffmpeg => Resolve("ffmpeg", "CLAPPER_FFMPEG");

    /// <summary>The ffprobe to use: <c>CLAPPER_FFPROBE</c>, PATH, or a known install folder.</summary>
    public static string Ffprobe => Resolve("ffprobe", "CLAPPER_FFPROBE");

    /// <summary>The whisper.cpp command line, or null when it is not installed.</summary>
    public static string? Whisper =>
        FromEnvironment("CLAPPER_WHISPER") ?? Find("whisper-cli") ?? Find("whisper-cpp");

    /// <summary>Full path of <paramref name="name"/>, or null when it is nowhere to be found.</summary>
    public static string? Find(string name)
    {
        var executable = OperatingSystem.IsWindows() ? name + ".exe" : name;
        return SearchDirectories()
            .Select(directory => Path.Combine(directory, executable))
            .FirstOrDefault(File.Exists);
    }

    /// <summary>What to tell the user when an executable cannot be started.</summary>
    public static string MissingToolMessage(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        return name is "ffmpeg" or "ffprobe"
            ? $"{name} was not found. Install it with: {FfmpegInstallCommand}"
            : $"'{fileName}' was not found. Check that it is installed and on PATH.";
    }

    /// <summary>The one-line ffmpeg install command for this operating system.</summary>
    public static string FfmpegInstallCommand =>
        OperatingSystem.IsWindows() ? "winget install Gyan.FFmpeg"
        : OperatingSystem.IsMacOS() ? "brew install ffmpeg-full"
        : "sudo apt install ffmpeg";

    /// <summary>Where to get whisper.cpp for this operating system.</summary>
    public static string WhisperInstallHint =>
        OperatingSystem.IsMacOS() ? "Install it with: brew install whisper-cpp"
        : "Download whisper-bin for your system from the newest release named \"b…\" at "
            + "https://github.com/ggml-org/whisper.cpp/releases, unpack it and add the folder with whisper-cli to PATH.";

    private static string Resolve(string name, string environmentVariable) =>
        FromEnvironment(environmentVariable) ?? Find(name) ?? name;

    private static string? FromEnvironment(string variable)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static IEnumerable<string> SearchDirectories()
    {
        yield return AppContext.BaseDirectory;

        if (OperatingSystem.IsMacOS())
        {
            // Homebrew's plain ffmpeg cannot draw text. The full one is not linked into PATH, so it is looked up first.
            yield return "/opt/homebrew/opt/ffmpeg-full/bin";
            yield return "/usr/local/opt/ffmpeg-full/bin";
        }

        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            yield return directory.Trim('"');
        }

        if (OperatingSystem.IsWindows())
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            yield return Path.Combine(local, "Microsoft", "WinGet", "Links");
            yield return Path.Combine(home, "scoop", "shims");
            yield return @"C:\ProgramData\chocolatey\bin";
            yield return @"C:\ffmpeg\bin";
        }
        else
        {
            yield return "/opt/homebrew/bin";
            yield return "/usr/local/bin";
        }
    }
}
