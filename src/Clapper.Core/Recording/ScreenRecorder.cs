using System.Diagnostics;
using System.Text;
using Clapper.Core.Runtime;

namespace Clapper.Core.Recording;

/// <summary>
/// Records screen (and optionally microphone and camera) by driving ffmpeg, and finalizes the result.
///
/// Crash safety: the recording is written as a sequence of complete MP4 chunks (ffmpeg's segment
/// muxer, 15 minutes each by default). A crash, a battery pull or a killed process therefore only
/// ever loses the chunk being written at that moment — every earlier chunk is already on disk and
/// <see cref="Finalize"/> stitches the chunks into one MP4 with a stream copy (no re-encode).
///
/// Stopping is graceful: "q" on ffmpeg's stdin makes it close the current chunk properly.
/// </summary>
public sealed class ScreenRecorder : IDisposable
{
    /// <summary>ffmpeg reports what went wrong last, so only the end of its output is worth keeping.</summary>
    private const int KeptErrorLines = 40;

    /// <summary>How long a bad device or window title gets to make ffmpeg give up right after the start.</summary>
    private static readonly TimeSpan StartupGrace = TimeSpan.FromSeconds(1.5);

    private readonly IProcessRunner _runner;
    private readonly string _ffmpeg;
    private readonly string _ffprobe;
    private readonly Queue<string> _stderr = new();
    private Process? _process;
    private string? _segmentPattern;

    public ScreenRecorder(IProcessRunner? runner = null, string? ffmpegPath = null, string? ffprobePath = null)
    {
        _runner = runner ?? new ProcessRunner();
        _ffmpeg = ffmpegPath ?? ToolLocator.Ffmpeg;
        _ffprobe = ffprobePath ?? ToolLocator.Ffprobe;
    }

    /// <summary>True while a recording process is running.</summary>
    public bool IsRecording => _process is { HasExited: false };

    /// <summary>The chunk output pattern of the running (or last) recording, e.g. <c>...\chunk_%03d.mp4</c>.</summary>
    public string? SegmentPattern => _segmentPattern;

    /// <summary>When the last frame was captured: the moment of the stop request, or of ffmpeg's own exit.</summary>
    public DateTimeOffset? StoppedAt { get; private set; }

    /// <summary>
    /// Starts a recording into <paramref name="takeDirectory"/>. Throws with ffmpeg's own explanation
    /// when it is missing or gives up right away (unknown window, busy camera, no display).
    /// </summary>
    public void Start(RecordingSpec spec, string takeDirectory)
    {
        if (IsRecording)
        {
            throw new InvalidOperationException("A recording is already running; stop it first.");
        }

        Directory.CreateDirectory(takeDirectory);
        _segmentPattern = Path.Combine(takeDirectory, "chunk_%03d.mp4");
        var cameraPath = spec.RecordCamera ? Path.Combine(takeDirectory, "camera_%03d.mp4") : null;

        var arguments = RecordingCommandBuilder.BuildRecordArguments(spec, _segmentPattern, cameraPath);

        lock (_stderr)
        {
            _stderr.Clear();
        }

        StoppedAt = null;
        _process?.Dispose();
        _process = new Process { StartInfo = ProcessRunner.CreateStartInfo(_ffmpeg, arguments) };
        _process.OutputDataReceived += (_, _) => { };
        _process.ErrorDataReceived += (_, e) => KeepErrorLine(e.Data);

        ProcessRunner.StartOrExplain(_process);
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine(); // drained continuously so long recordings never block on a full pipe

        if (_process.WaitForExit(StartupGrace))
        {
            _process.WaitForExit();
            if (_process.ExitCode != 0)
            {
                throw new InvalidOperationException($"The recording could not start. ffmpeg says: {ErrorSummary()}");
            }
        }
    }

    /// <summary>The spec with the fastest way of reading the screen that works on this machine.</summary>
    public RecordingSpec ChooseMethod(RecordingSpec spec) => CaptureProbe.Choose(spec, _runner, _ffmpeg);

    private void KeepErrorLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        lock (_stderr)
        {
            _stderr.Enqueue(line.Trim());
            if (_stderr.Count > KeptErrorLines)
            {
                _stderr.Dequeue();
            }
        }
    }

    /// <summary>The last things ffmpeg said, without its progress lines.</summary>
    public string ErrorSummary()
    {
        lock (_stderr)
        {
            return string.Join(' ', _stderr.Where(l => !l.StartsWith("frame=", StringComparison.Ordinal)).TakeLast(3));
        }
    }

    /// <summary>
    /// Stops the recording gracefully ("q" on stdin) and waits for ffmpeg to close the last chunk.
    /// Returns the process result; a recording that was never started reports exit code -1.
    /// </summary>
    public ProcessResult Stop(TimeSpan? timeout = null)
    {
        if (_process is null)
        {
            return new ProcessResult(-1, string.Empty, "No recording was started.", false);
        }

        if (!_process.HasExited)
        {
            try
            {
                StoppedAt ??= DateTimeOffset.UtcNow;
                _process.StandardInput.WriteLine("q");
                _process.StandardInput.Flush();
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            {
                // stdin already closed; the process is on its way out.
            }

            if (!_process.WaitForExit(timeout ?? TimeSpan.FromMinutes(2)))
            {
                ProcessRunner.KillTree(_process);
                _process.WaitForExit(); // parameterless: also flushes the async output readers
                return new ProcessResult(-1, string.Empty, "The recording did not stop in time and was killed; earlier chunks are safe.", true);
            }
        }

        _process.WaitForExit(); // flush the async output readers
        StoppedAt ??= _process.ExitTime;
        return new ProcessResult(_process.ExitCode, string.Empty, ErrorSummary(), false);
    }

    /// <summary>Blocks until the recording process exits (its own <c>-t</c> limit, a crash, or an external stop).</summary>
    public void WaitForCompletion() => _process?.WaitForExit();

    /// <summary>
    /// Hard-kills the recording process — the recovery path for a hung ffmpeg. Every chunk closed
    /// before the kill stays on disk and <see cref="Finalize"/> still produces a video from them;
    /// only the chunk being written at the kill moment is lost. Prefer <see cref="Stop"/> for a
    /// clean finish.
    /// </summary>
    public void KillRecording()
    {
        if (_process is { HasExited: false })
        {
            ProcessRunner.KillTree(_process);
            _process.WaitForExit(5000);
        }
    }

    /// <summary>All recording chunks in <paramref name="takeDirectory"/>, in order.</summary>
    public static IReadOnlyList<string> ListChunks(string takeDirectory, string prefix = "chunk") =>
        Directory.Exists(takeDirectory)
            ? [.. Directory.EnumerateFiles(takeDirectory, prefix + "_*.mp4").OrderBy(f => f, StringComparer.Ordinal)]
            : [];

    /// <summary>
    /// Finalizes a recording: concatenates the complete chunks into <paramref name="outputPath"/>
    /// with a stream copy, then deletes the chunks (the final MP4 replaces them).
    ///
    /// Safe to call after a crash: the chunk being written when the process died is truncated
    /// (its MP4 header was never closed), so it is probed and skipped — every chunk before it is
    /// a complete file and makes it into the final video.
    /// </summary>
    public ProcessResult Finalize(string takeDirectory, string outputPath, string prefix = "chunk")
    {
        var chunks = ListChunks(takeDirectory, prefix);
        if (chunks.Count == 0)
        {
            return new ProcessResult(1, string.Empty, "No recording chunks found — nothing was recorded.", false);
        }

        // Keep only chunks that are complete and playable; a killed recording leaves the last one truncated.
        var playable = chunks.Where(IsPlayableChunk).ToList();
        if (playable.Count == 0)
        {
            return new ProcessResult(1, string.Empty, "No complete recording chunks found — the recording was interrupted too early.", false);
        }

        var listPath = Path.Combine(takeDirectory, "concat.txt");
        File.WriteAllText(listPath, RecordingCommandBuilder.BuildConcatListContent(playable), new UTF8Encoding(false));

        var result = _runner.Run(_ffmpeg, RecordingCommandBuilder.BuildConcatArguments(listPath, outputPath),
            timeout: TimeSpan.FromMinutes(30));

        if (result.Success)
        {
            File.Delete(listPath);
            foreach (var chunk in chunks)
            {
                try
                {
                    File.Delete(chunk);
                }
                catch (IOException)
                {
                    // A chunk locked by something else: leave it; the final video is what matters.
                }
            }
        }

        return result;
    }

    /// <summary>True when ffprobe can read the chunk — i.e. its MP4 header was properly closed.</summary>
    private bool IsPlayableChunk(string chunkPath)
    {
        var result = _runner.Run(_ffprobe, Clapper.Core.Export.FfmpegCommandBuilder.BuildProbeArguments(chunkPath),
            timeout: TimeSpan.FromSeconds(30));
        return result.Success;
    }

    /// <summary>Lists the machine's cameras and microphones. Empty when none exist.</summary>
    public IReadOnlyList<CaptureDevice> ListDevices()
    {
        if (OperatingSystem.IsLinux())
        {
            return [
                new CaptureDevice("default", IsVideo: false), // PulseAudio and PipeWire both answer to this name
                .. Directory.EnumerateFiles("/dev", "video*").Order(StringComparer.Ordinal).Select(path => new CaptureDevice(path, IsVideo: true)),
            ];
        }

        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        // -list_devices exits non-zero by design ("Error opening input file dummy"); the devices are in stderr.
        var result = _runner.Run(_ffmpeg, RecordingCommandBuilder.BuildDeviceListArguments(), timeout: TimeSpan.FromSeconds(30));
        return RecordingCommandBuilder.ParseDeviceList(result.StdErr);
    }

    public void Dispose()
    {
        if (IsRecording)
        {
            Stop(TimeSpan.FromSeconds(30));
        }

        _process?.Dispose();
        GC.SuppressFinalize(this);
    }
}