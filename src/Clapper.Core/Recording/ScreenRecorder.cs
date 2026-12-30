using System.Diagnostics;
using System.Text;
using Clapper.Core.Runtime;

namespace Clapper.Core.Recording;

/// <summary>
/// Records screen (and optionally mic + camera) by driving ffmpeg, and finalizes the result.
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
    private const int StderrCaptureLimit = 16_384;

    private readonly IProcessRunner _runner;
    private readonly string _ffmpeg;
    private readonly string _ffprobe;
    private readonly StringBuilder _stderr = new();
    private Process? _process;
    private string? _segmentPattern;

    public ScreenRecorder(IProcessRunner? runner = null, string? ffmpegPath = null, string? ffprobePath = null)
    {
        _runner = runner ?? new ProcessRunner();
        _ffmpeg = ffmpegPath ?? (OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
        _ffprobe = ffprobePath ?? (OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    }

    /// <summary>True while a recording process is running.</summary>
    public bool IsRecording => _process is { HasExited: false };

    /// <summary>The chunk output pattern of the running (or last) recording, e.g. <c>...\chunk_%03d.mp4</c>.</summary>
    public string? SegmentPattern => _segmentPattern;

    /// <summary>Starts a recording into <paramref name="takeDirectory"/>. Returns false when ffmpeg could not start.</summary>
    public bool Start(RecordingSpec spec, string takeDirectory)
    {
        if (IsRecording)
        {
            throw new InvalidOperationException("A recording is already running; stop it first.");
        }

        Directory.CreateDirectory(takeDirectory);
        _segmentPattern = Path.Combine(takeDirectory, "chunk_%03d.mp4");
        var cameraPath = spec.RecordCamera ? Path.Combine(takeDirectory, "camera.mp4") : null;

        var arguments = RecordingCommandBuilder.BuildRecordArguments(spec, _segmentPattern, cameraPath);

        var startInfo = new ProcessStartInfo
        {
            FileName = _ffmpeg,
            RedirectStandardInput = true, // "q" stops the recording gracefully
            RedirectStandardOutput = true,
            RedirectStandardError = true, // drained continuously so long recordings never block on a full pipe
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        _stderr.Clear();
        _process = new Process { StartInfo = startInfo, EnableRaisingEvents = false };
        _process.OutputDataReceived += (_, e) => { /* progress noise; nothing needed from stdout */ };
        _process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null && _stderr.Length < StderrCaptureLimit)
            {
                _stderr.AppendLine(e.Data);
            }
        };

        _process.Start();
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        return true;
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
                _process.StandardInput.WriteLine("q");
                _process.StandardInput.Flush();
            }
            catch (InvalidOperationException)
            {
                // stdin already closed; the process is on its way out.
            }

            if (!_process.WaitForExit(timeout ?? TimeSpan.FromMinutes(2)))
            {
                try
                {
                    _process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // Already gone.
                }

                _process.WaitForExit(); // parameterless: also flushes the async output readers
                return new ProcessResult(-1, string.Empty, "The recording did not stop in time and was killed; earlier chunks are safe.", true);
            }
        }

        _process.WaitForExit(); // flush the async output readers
        return new ProcessResult(_process.ExitCode, string.Empty, _stderr.ToString(), false);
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
            try
            {
                _process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Already gone.
            }

            _process.WaitForExit(5000);
        }
    }

    /// <summary>All recording chunks in <paramref name="takeDirectory"/>, in order.</summary>
    public static IReadOnlyList<string> ListChunks(string takeDirectory) =>
        Directory.Exists(takeDirectory)
            ? [.. Directory.EnumerateFiles(takeDirectory, "chunk_*.mp4").OrderBy(f => f, StringComparer.Ordinal)]
            : [];

    /// <summary>
    /// Finalizes a recording: concatenates the complete chunks into <paramref name="outputPath"/>
    /// with a stream copy, then deletes the chunks (the final MP4 replaces them).
    ///
    /// Safe to call after a crash: the chunk being written when the process died is truncated
    /// (its MP4 header was never closed), so it is probed and skipped — every chunk before it is
    /// a complete file and makes it into the final video.
    /// </summary>
    public ProcessResult Finalize(string takeDirectory, string outputPath)
    {
        var chunks = ListChunks(takeDirectory);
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

    /// <summary>Lists the machine's DirectShow cameras and microphones. Empty when none exist.</summary>
    public IReadOnlyList<DshowDevice> ListDevices()
    {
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