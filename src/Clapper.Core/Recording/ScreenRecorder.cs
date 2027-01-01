using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PatBaumgartner.Clapper.Core.Runtime;

namespace PatBaumgartner.Clapper.Core.Recording;

/// <summary>
/// Records screen (and optionally microphone, system sound and camera) by driving ffmpeg, and finalizes the result.
///
/// Crash safety: the recording is written as a sequence of complete MP4 chunks (ffmpeg's segment
/// muxer, 15 minutes each by default). A crash, a battery pull or a killed process therefore only
/// ever loses the chunk being written at that moment — every earlier chunk is already on disk and
/// <see cref="Finalize"/> stitches the chunks into one MP4 with a stream copy (no re-encode).
///
/// Stopping is graceful: "q" on ffmpeg's stdin makes it close the current chunk properly.
/// </summary>
public sealed partial class ScreenRecorder : IDisposable
{
    /// <summary>ffmpeg reports what went wrong last, so only the end of its output is worth keeping.</summary>
    private const int KeptErrorLines = 40;

    /// <summary>How long a bad device or window title gets to make ffmpeg give up right after the start.</summary>
    private static readonly TimeSpan StartupGrace = TimeSpan.FromSeconds(1.5);

    /// <summary>ffmpeg reports the start of the picture for the first seconds; after this long it is known.</summary>
    private static readonly TimeSpan PictureStartSettles = TimeSpan.FromSeconds(3);

    /// <summary>An ffmpeg that has not reported a frame after this long never will.</summary>
    private static readonly TimeSpan PictureStartTimeout = TimeSpan.FromSeconds(15);

    /// <summary>How long the first picture may take. Opening a microphone alone can take two seconds.</summary>
    internal TimeSpan FirstPictureTimeout { get; init; } = TimeSpan.FromSeconds(10);

    private const string SystemSoundFile = "system-sound.pcm";

    private readonly IProcessRunner _runner;
    private readonly string _ffmpeg;
    private readonly string _ffprobe;
    private readonly Queue<string> _stderr = new();
    private Process? _process;
    private string? _segmentPattern;
    private SystemSoundRecorder? _systemSound;
    private DateTimeOffset _startedAt;
    private volatile bool _isOver;
    private string? _warning;
    private DateTimeOffset? _firstReportAt;
    private DateTimeOffset? _pictureStart;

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
    /// when it is missing or gives up right away (busy camera, no display). When the graphics card
    /// delivers no picture, the next slower way is tried, so that nobody talks for an hour to a recording that is empty.
    /// </summary>
    public void Start(RecordingSpec spec, string takeDirectory)
    {
        while (!TryStart(spec, takeDirectory))
        {
            spec = spec with
            {
                Method = spec.Method switch
                {
                    CaptureMethod.GpuEncoded => CaptureMethod.Gpu,
                    CaptureMethod.Gpu => CaptureMethod.Gdi,
                    _ => throw new InvalidOperationException($"The recording could not start: no picture arrived. ffmpeg says: {ErrorSummary()}"),
                },
            };
        }
    }

    /// <summary>False when ffmpeg runs but records nothing.</summary>
    private bool TryStart(RecordingSpec spec, string takeDirectory)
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
            _firstReportAt = null;
            _pictureStart = null;
        }

        _warning = null;
        StoppedAt = null;
        _startedAt = DateTimeOffset.UtcNow;
        _isOver = false;
        _process?.Dispose();
        _process = new Process { StartInfo = ProcessRunner.CreateStartInfo(_ffmpeg, arguments) };
        _process.OutputDataReceived += (_, _) => { };
        _process.ErrorDataReceived += (_, e) => KeepErrorLine(e.Data);

        try
        {
            StartSystemSound(spec, takeDirectory); // first, so that nothing is missing once the picture starts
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

            if (HasPicture(takeDirectory))
            {
                return true;
            }

            KillRecording();
            return false;
        }
        catch
        {
            StopSystemSound(); // its file is in the take folder, which is about to be deleted
            _process.Dispose();
            _process = null;
            throw;
        }
    }

    /// <summary>Waits for the first chunk; ffmpeg creates it with the first picture.</summary>
    private bool HasPicture(string takeDirectory)
    {
        var patience = Stopwatch.StartNew();
        while (ListChunks(takeDirectory).Count == 0)
        {
            if (_process is not { HasExited: false } || patience.Elapsed > FirstPictureTimeout)
            {
                return ListChunks(takeDirectory).Count > 0;
            }

            Thread.Sleep(50);
        }

        return true;
    }

    private void StartSystemSound(RecordingSpec spec, string takeDirectory)
    {
        if (!spec.RecordSystemSound)
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            _systemSound = new SystemSoundRecorder(Path.Combine(takeDirectory, SystemSoundFile), FindPictureStart);
            _systemSound.Start();
        }
        else
        {
            CheckSystemSound(); // ffmpeg records it, but would only say "Input/output error"
        }
    }

    private void StopSystemSound()
    {
        if (OperatingSystem.IsWindows() && _systemSound is { } systemSound)
        {
            _isOver = true;
            _warning = systemSound.Stop();
            systemSound.Dispose();
        }

        _systemSound = null;
    }

    /// <summary>When the first frame was captured, as ffmpeg reported it. Only measured for system sound on Windows.</summary>
    internal DateTimeOffset? PictureStart
    {
        get
        {
            lock (_stderr)
            {
                return _pictureStart;
            }
        }
    }

    /// <summary>When the first frame was captured, or null while that is still being measured.</summary>
    private DateTimeOffset? FindPictureStart()
    {
        lock (_stderr)
        {
            var now = DateTimeOffset.UtcNow;
            return _firstReportAt is { } first
                ? _isOver || now - first > PictureStartSettles ? _pictureStart : null
                : _isOver || now - _startedAt > PictureStartTimeout ? _startedAt : null;
        }
    }

    /// <summary>Throws a readable message when the sound of this computer cannot be recorded.</summary>
    public void CheckSystemSound()
    {
        if (OperatingSystem.IsWindows())
        {
            SystemSoundRecorder.Check();
        }
        else if (!OperatingSystem.IsLinux())
        {
            throw new InvalidOperationException("The sound of this computer can only be recorded on Windows and Linux. Record without it.");
        }
        else if (_runner.Run(_ffmpeg, RecordingCommandBuilder.BuildSystemSoundProbeArguments(), timeout: TimeSpan.FromSeconds(10)) is { Success: false } result)
        {
            throw new InvalidOperationException(
                $"The sound of this computer cannot be recorded. It needs PulseAudio or PipeWire, a playback device and an ffmpeg with PulseAudio support. ffmpeg says: {result.StdErr.Trim()}");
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
            if (RecordingCommandBuilder.ParsePictureStart(line) is { } start)
            {
                _firstReportAt ??= DateTimeOffset.UtcNow;
                _pictureStart = _pictureStart < start ? _pictureStart : start;
                return;
            }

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
                StopSystemSound();
                return new ProcessResult(-1, string.Empty, "The recording did not stop in time and was killed; earlier chunks are safe.", true);
            }
        }

        _process.WaitForExit(); // flush the async output readers
        StoppedAt ??= _process.ExitTime;
        StopSystemSound();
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

        StopSystemSound();
    }

    /// <summary>All recording chunks in <paramref name="takeDirectory"/>, in order.</summary>
    public static IReadOnlyList<string> ListChunks(string takeDirectory, string prefix = "chunk") =>
        Directory.Exists(takeDirectory)
            ? [.. Directory.EnumerateFiles(takeDirectory, prefix + "_*.mp4").OrderBy(f => f, StringComparer.Ordinal)]
            : [];

    /// <summary>
    /// Finalizes a recording: concatenates the complete chunks into <paramref name="outputPath"/>
    /// with a stream copy, then deletes the chunks (the final MP4 replaces them). System sound that
    /// was recorded beside them is mixed in; when that fails the take is saved without it and the
    /// file is kept.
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
        var voiceChannels = 0;
        var playable = chunks.Where(chunk => IsPlayableChunk(chunk, ref voiceChannels)).ToList();
        if (playable.Count == 0)
        {
            return new ProcessResult(1, string.Empty, "No complete recording chunks found — the recording was interrupted too early.", false);
        }

        var listPath = Path.Combine(takeDirectory, "concat.txt");
        File.WriteAllText(listPath, RecordingCommandBuilder.BuildConcatListContent(playable), new UTF8Encoding(false));

        var soundPath = Path.Combine(takeDirectory, SystemSoundFile);
        ProcessResult? mixed = prefix == "chunk" && File.Exists(soundPath) && new FileInfo(soundPath).Length > 0
            ? _runner.Run(_ffmpeg, RecordingCommandBuilder.BuildConcatArguments(listPath, soundPath, voiceChannels, outputPath),
                timeout: TimeSpan.FromHours(2))
            : null;
        if (mixed is { Success: false })
        {
            _warning = $"The sound of this PC could not be mixed in. It is kept in {soundPath}.";
        }

        var result = mixed is { Success: true } done
            ? done
            : _runner.Run(_ffmpeg, RecordingCommandBuilder.BuildConcatArguments(listPath, outputPath), timeout: TimeSpan.FromMinutes(30));

        if (result.Success)
        {
            File.Delete(listPath);
            foreach (var chunk in mixed is { Success: true } ? chunks.Append(soundPath) : chunks)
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

    /// <summary>What is missing from the last take although it was saved, or null. Asking again gives null.</summary>
    public string? TakeWarning() => Interlocked.Exchange(ref _warning, null);

    /// <summary>True when ffprobe can read the chunk — i.e. its MP4 header was properly closed.</summary>
    private bool IsPlayableChunk(string chunkPath, ref int voiceChannels)
    {
        var result = _runner.Run(_ffprobe, Clapper.Core.Export.FfmpegCommandBuilder.BuildProbeArguments(chunkPath),
            timeout: TimeSpan.FromSeconds(30));
        if (result.Success && ChannelCount().Match(result.StdOut) is { Success: true } channels)
        {
            voiceChannels = int.Parse(channels.Groups[1].Value, CultureInfo.InvariantCulture);
        }

        return result.Success;
    }

    [GeneratedRegex("\"channels\": (\\d+)")]
    private static partial Regex ChannelCount();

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

        StopSystemSound();
        _process?.Dispose();
        _process = null; // disposing twice is allowed
        GC.SuppressFinalize(this);
    }
}