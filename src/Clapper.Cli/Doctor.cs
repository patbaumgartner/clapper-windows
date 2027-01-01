using PatBaumgartner.Clapper.Core.Export;
using PatBaumgartner.Clapper.Core.Recording;
using PatBaumgartner.Clapper.Core.Runtime;
using PatBaumgartner.Clapper.Core.Storage;
using PatBaumgartner.Clapper.Core.Transcription;

namespace PatBaumgartner.Clapper.Cli;

/// <summary>`clapper doctor`: says what works on this machine, and how to get what does not.</summary>
public static class Doctor
{
    /// <summary>Returns 0 when everything required is there; missing optional parts do not fail the check.</summary>
    public static int Run(Options options, TextWriter stdout)
    {
        var healthy = true;
        var exporter = new FfmpegExporter(new ProcessRunner(), options.Value("ffmpeg"), options.Value("ffprobe"));

        Check("ffmpeg", required: true, exporter.Version);
        Check("titles and burned-in captions", required: false, () => exporter.CanDrawText()
            ? "supported by this ffmpeg"
            : throw new InvalidOperationException($"this ffmpeg cannot draw text; get a complete one with: {ToolLocator.FfmpegInstallCommand}"));
        Check("project folder", required: true, () => WritableFolder(options.Value("root") ?? ProjectStore.DefaultRoot));
        Check("screen recording", required: false, () => DescribeScreen(options));
        Check("microphone and camera", required: false, DescribeDevices);
        Check("system sound", required: false, DescribeSystemSound);
        Check("whisper.cpp (captions, filler words)", required: false, () => ToolLocator.Whisper
            ?? throw new InvalidOperationException($"not found. {ToolLocator.WhisperInstallHint}"));
        Check("whisper model", required: false, () => TranscriptionService.FindModel());
        Check("shell and editor events", required: false, () => File.Exists(ProjectStore.StagingFilePath)
            ? ProjectStore.StagingFilePath
            : throw new InvalidOperationException("nothing logged yet; see tools/shell and tools/vscode-clapper-extension"));

        stdout.WriteLine();
        stdout.WriteLine(healthy ? "Ready to go. Try: clapper demo" : "Fix the lines marked ✗ first.");
        return healthy ? 0 : 1;

        void Check(string name, bool required, Func<string> probe)
        {
            try
            {
                stdout.WriteLine($"✓ {name}: {probe()}");
            }
            catch (Exception ex)
            {
                healthy &= !required;
                stdout.WriteLine($"{(required ? "✗" : "–")} {name}: {ex.Message}");
            }
        }

        string DescribeSystemSound()
        {
            using var recorder = new ScreenRecorder(new ProcessRunner(), options.Value("ffmpeg"));
            recorder.CheckSystemSound();
            return "can be recorded with --system-sound";
        }

        string DescribeDevices()
        {
            using var recorder = new ScreenRecorder(new ProcessRunner(), options.Value("ffmpeg"));
            var devices = recorder.ListDevices();
            return devices.Count > 0
                ? string.Join(", ", devices.Select(d => d.Name))
                : throw new InvalidOperationException("none found");
        }
    }

    private static string WritableFolder(string path)
    {
        Directory.CreateDirectory(path);
        var probe = Path.Combine(path, $".clapper-doctor-{Guid.NewGuid():N}");
        File.WriteAllText(probe, string.Empty);
        File.Delete(probe);
        return path;
    }

    private static string DescribeScreen(Options options)
    {
        switch (CapturePlatforms.Current)
        {
            case CapturePlatform.Windows:
                var displays = Displays.All();
                using (var recorder = new ScreenRecorder(new ProcessRunner(), options.Value("ffmpeg")))
                {
                    var method = recorder.ChooseMethod(new RecordingSpec { Region = displays.Count > 0 ? displays[0].Region : null }).Method;
                    return $"{string.Join(", ", displays)}; " + method switch
                    {
                        CaptureMethod.GpuEncoded => "recorded and encoded by the graphics card",
                        CaptureMethod.Gpu => "recorded by the graphics card",
                        _ => "recorded the compatible way, which is slow on large screens",
                    };
                }

            case CapturePlatform.LinuxX11 when Environment.GetEnvironmentVariable("DISPLAY") is { Length: > 0 } display:
                return Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is { Length: > 0 }
                    ? $"X11 display {display}, but this is a Wayland session: only X11 windows are visible to the recorder"
                    : $"X11 display {display}";
            case CapturePlatform.LinuxX11:
                throw new InvalidOperationException("no X11 display");
            default:
                throw new InvalidOperationException("not supported here; import videos with clapper add");
        }
    }
}
