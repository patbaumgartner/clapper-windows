using PatBaumgartner.Clapper.Core.Recording;
using Xunit;

namespace PatBaumgartner.Clapper.Core.Tests;

/// <summary>A stand-in for ffmpeg that runs but records nothing, as a graphics driver once made it do.</summary>
public sealed class FirstPictureTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("clapper-picture-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private ScreenRecorder Recorder(string script)
    {
        var ffmpeg = Path.Combine(_folder, "ffmpeg");
        File.WriteAllText(ffmpeg, "#!/bin/sh\n" + script);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(ffmpeg, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return new ScreenRecorder(ffmpegPath: ffmpeg) { FirstPictureTimeout = TimeSpan.FromMilliseconds(200) };
    }

    private static readonly RecordingSpec Screen = new() { Platform = CapturePlatform.Windows, Method = CaptureMethod.GpuEncoded };

    [SkippableFact]
    public void A_graphics_card_without_a_picture_is_replaced_by_the_slow_way()
    {
        Skip.If(OperatingSystem.IsWindows(), "The stand-in is a shell script.");
        var take = Path.Combine(_folder, "take");
        using var recorder = Recorder($$"""
            echo "$*" >> '{{_folder}}/calls'
            case "$*" in *gdigrab*) : > '{{take}}/chunk_000.mp4';; esac
            exec sleep 30
            """);

        recorder.Start(Screen, take);

        Assert.True(recorder.IsRecording);
        var calls = File.ReadAllLines(Path.Combine(_folder, "calls"));
        Assert.Equal(3, calls.Length);
        Assert.Contains("h264_mf", calls[0]);
        Assert.Contains("ddagrab", calls[1]);
        Assert.Contains("gdigrab", calls[2]);
        recorder.KillRecording();
    }

    [SkippableFact]
    public void Without_any_picture_the_recording_does_not_start()
    {
        Skip.If(OperatingSystem.IsWindows(), "The stand-in is a shell script.");
        using var recorder = Recorder("echo 'the display is asleep' >&2\nexec sleep 30\n");

        var error = Assert.Throws<InvalidOperationException>(() => recorder.Start(Screen, Path.Combine(_folder, "take")));

        Assert.Contains("no picture arrived", error.Message);
        Assert.Contains("the display is asleep", error.Message);
        Assert.False(recorder.IsRecording);
    }
}
