using System.Diagnostics;
using System.Runtime.InteropServices;
using PatBaumgartner.Clapper.Core.Export;
using PatBaumgartner.Clapper.Core.Recording;
using PatBaumgartner.Clapper.Core.Runtime;
using PatBaumgartner.Clapper.Core.Storage;
using Xunit;

namespace PatBaumgartner.Clapper.Core.Tests;

/// <summary>Mixes and records with the real ffmpeg and listens to the result.</summary>
public sealed class SystemSoundTests : IDisposable
{
    private const int VoicePitch = 440;
    private const int SystemPitch = 1240;

    private readonly string _root = Directory.CreateTempSubdirectory("clapper-sound-").FullName;
    private readonly ProcessRunner _runner = new();
    private readonly ScreenRecorder _recorder = new();

    public void Dispose()
    {
        _recorder.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    [SkippableTheory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void System_sound_is_mixed_in_as_loud_as_it_was_and_ends_with_the_picture(int voiceChannels)
    {
        RequireFfmpeg();
        for (var i = 0; i < 2; i++)
        {
            string[] voice = voiceChannels > 0
                ? ["-f", "lavfi", "-i", $"aevalsrc=0.25*sin({VoicePitch}*2*PI*t):s=48000:d=2", "-ac", $"{voiceChannels}", "-c:a", "aac"]
                : ["-an"];
            // ffmpeg makes mono quieter when it turns it into stereo; the reference must not be.
            if (voiceChannels == 2)
            {
                voice[3] = $"aevalsrc=0.25*sin({VoicePitch}*2*PI*t)|0.25*sin({VoicePitch}*2*PI*t):s=48000:d=2";
            }

            Ffmpeg(["-f", "lavfi", "-i", "testsrc2=s=320x180:r=30:d=2", .. voice, "-c:v", "libx264", Path.Combine(_root, $"chunk_00{i}.mp4")]);
        }

        // One second of silence, one of sound, and then the file ends before the picture does.
        Ffmpeg(["-f", "lavfi", "-i", $"aevalsrc=0.25*sin({SystemPitch}*2*PI*t)*gte(t\\,1)|0.25*sin({SystemPitch}*2*PI*t)*gte(t\\,1):s=48000:d=2",
            "-f", "s16le", Path.Combine(_root, "system-sound.pcm")]);

        var video = Path.Combine(_root, "video.mp4");
        Assert.True(_recorder.Finalize(_root, video).Success);
        Assert.Null(_recorder.TakeWarning());

        Assert.InRange(new FfmpegExporter(_runner).Probe(video).DurationSeconds!.Value, 3.95, 4.1);
        var sound = Decode(video);
        Assert.InRange(Loudness(sound, SystemPitch, 0.1, 0.9), 0, 0.01);
        Assert.InRange(Loudness(sound, SystemPitch, 1.1, 1.9), 0.23, 0.27);
        Assert.InRange(Loudness(sound, SystemPitch, 2.1, 3.9), 0, 0.01);
        foreach (var from in new[] { 0.1, 1.1, 3.1 })
        {
            Assert.InRange(Loudness(sound, VoicePitch, from, from + 0.8), voiceChannels > 0 ? 0.23 : 0, voiceChannels > 0 ? 0.27 : 0.01);
        }

        Assert.Equal([video], Directory.GetFiles(_root)); // chunks and sound are in the video now
    }

    [SkippableFact]
    public void Sound_that_cannot_be_mixed_costs_a_warning_not_the_take()
    {
        RequireFfmpeg();
        Ffmpeg(["-f", "lavfi", "-i", "testsrc2=s=320x180:r=30:d=1", "-c:v", "libx264", Path.Combine(_root, "chunk_000.mp4")]);
        var soundPath = Path.Combine(_root, "system-sound.pcm");
        File.WriteAllBytes(soundPath, [1]); // not even one sample

        var video = Path.Combine(_root, "video.mp4");
        using var recorder = new ScreenRecorder(new FailingMixer());
        Assert.True(recorder.Finalize(_root, video).Success);

        Assert.Contains(soundPath, recorder.TakeWarning());
        Assert.Null(recorder.TakeWarning());
        Assert.True(File.Exists(soundPath));
        Assert.True(File.Exists(video));
    }

    /// <summary>Plays a quiet tone, so it needs a playback device. Runners in the cloud have none.</summary>
    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void What_the_computer_plays_is_recorded_at_the_right_time(bool withVoice)
    {
        RequireFfmpeg();
        try
        {
            _recorder.CheckSystemSound();
        }
        catch (InvalidOperationException ex)
        {
            Skip.If(true, ex.Message);
        }

        var tone = Path.Combine(_root, "tone.wav");
        Ffmpeg(["-f", "lavfi", "-i", $"aevalsrc=0.05*sin({SystemPitch}*2*PI*t):s=48000:d=1", tone]);

        var store = new ProjectStore(Path.Combine(_root, "store"));
        var project = store.CreateProject("Sound");
        using var service = new RecordingService(store, _recorder);
        var takeId = service.Start(
            new RecordingSpec { TestPattern = true, RecordSystemSound = true, RecordMic = withVoice, Width = 320, Height = 180 }, project.Id, "Take");
        Thread.Sleep(2500);
        var playedAt = DateTimeOffset.UtcNow;
        Play(tone);
        Thread.Sleep(1500); // nothing plays: this pause has to keep its length
        var playedAgainAt = DateTimeOffset.UtcNow;
        Play(tone);
        Thread.Sleep(500);
        service.Stop();
        var outcome = service.Finish(project.Id, takeId);
        Assert.True(outcome.Success, outcome.Error);
        Assert.Null(outcome.Warning);

        var sound = Decode(outcome.VideoPath!);
        var heardAt = FirstHeard(sound, SystemPitch, from: 0);
        var heardAgainAt = FirstHeard(sound, SystemPitch, from: heardAt + 1.5);
        var (start, margin) = _recorder.PictureStart is { } measured
            ? (measured, 0.1) // nothing can be heard before it was played
            : (store.LoadTake(project.Id, takeId)!.StartedAt, 0.5);
        var expectedAt = (playedAt - start).TotalSeconds;
        Assert.InRange(heardAt, expectedAt - margin, expectedAt + 1.5); // wireless headphones take a while to wake up
        var pause = (playedAgainAt - playedAt).TotalSeconds;
        Assert.InRange(heardAgainAt - heardAt, pause - 1.2, pause + 0.4); // and may be awake the second time
        Assert.InRange(Loudness(sound, SystemPitch, heardAt + 0.1, heardAt + 0.8), 0.005, 0.08);
        Assert.InRange(Loudness(sound, SystemPitch, 0.1, heardAt - 0.2), 0, 0.002);
        Assert.InRange(Loudness(sound, SystemPitch, heardAt + 1.2, heardAt + 1.5), 0, 0.002);
        Assert.InRange(Loudness(sound, VoicePitch, 0.2, 1.5), withVoice ? 0.05 : 0, withVoice ? 0.2 : 0.002);
    }

    // ---------------------------------------------------------------- helpers

    private const int Rate = 8000;

    private void RequireFfmpeg()
    {
        try
        {
            new FfmpegExporter(_runner).Version();
        }
        catch (InvalidOperationException ex)
        {
            Skip.If(true, ex.Message);
        }
    }

    private void Ffmpeg(IEnumerable<string> arguments)
    {
        var result = _runner.Run(ToolLocator.Ffmpeg, ["-v", "error", "-y", .. arguments]);
        Assert.True(result.Success, result.StdErr);
    }

    /// <summary>The left channel, so that turning stereo into mono cannot change how loud it is.</summary>
    private double[] Decode(string video)
    {
        var path = Path.Combine(_root, "decoded.pcm");
        Ffmpeg(["-i", video, "-af", "pan=mono|c0=c0", "-ar", $"{Rate}", "-f", "s16le", path]);
        var samples = MemoryMarshal.Cast<byte, short>(File.ReadAllBytes(path)).ToArray().Select(s => s / 32768.0).ToArray();
        File.Delete(path);
        return samples;
    }

    /// <summary>
    /// Amplitude of one pitch, so that whatever else the computer plays does not matter. Averaged over
    /// short pieces: some virtual sound cards skip a little, and that is not what is tested here.
    /// </summary>
    private static double Loudness(double[] sound, int pitch, double from, double to)
    {
        const int piece = Rate / 20; // both pitches complete whole waves in it, so neither is mistaken for the other
        var amplitudes = new List<double>();
        for (var start = Math.Max(0, (int)(from * Rate)); start + piece <= Math.Min(sound.Length, (int)(to * Rate)); start += piece)
        {
            double sine = 0, cosine = 0;
            for (var i = start; i < start + piece; i++)
            {
                sine += sound[i] * Math.Sin(2 * Math.PI * pitch * i / Rate);
                cosine += sound[i] * Math.Cos(2 * Math.PI * pitch * i / Rate);
            }

            amplitudes.Add(2 * Math.Sqrt(sine * sine + cosine * cosine) / piece);
        }

        return amplitudes.DefaultIfEmpty().Average();
    }

    private static double FirstHeard(double[] sound, int pitch, double from)
    {
        for (var at = from; at < (double)sound.Length / Rate; at += 0.01)
        {
            if (Loudness(sound, pitch, at, at + 0.05) > 0.01)
            {
                return at;
            }
        }

        throw new Xunit.Sdk.XunitException("The tone is not in the recording.");
    }

    private static void Play(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.True(PlaySound(path, 0, 0x0002_0000)); // from a file, and wait until it is over
            return;
        }

        using var player = Process.Start("paplay", [path]);
        player.WaitForExit();
    }

    [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "PlaySoundW")]
    private static extern bool PlaySound(string path, nint module, uint flags);

    /// <summary>The real ffmpeg, except that it refuses to mix.</summary>
    private sealed class FailingMixer : IProcessRunner
    {
        private readonly ProcessRunner _runner = new();

        public ProcessResult Run(string fileName, IEnumerable<string> arguments, TimeSpan? timeout = null, string? workingDirectory = null,
            Action<string>? onOutputLine = null, CancellationToken cancellationToken = default) =>
            arguments.Contains("-filter_complex")
                ? new ProcessResult(1, string.Empty, "no", false)
                : _runner.Run(fileName, arguments, timeout, workingDirectory, onOutputLine, cancellationToken);
    }
}
