using Clapper.Core.Domain;
using Clapper.Core.Export;
using Clapper.Core.Runtime;
using Clapper.Core.Storage;

namespace Clapper.Core.Recording;

/// <summary>What a finished recording produced.</summary>
/// <param name="Success">True when the take was recorded, finalized and saved.</param>
/// <param name="TakeId">The take that was created, when one was.</param>
/// <param name="VideoPath">The finalized video.mp4, when recording succeeded.</param>
/// <param name="DurationSeconds">Duration of the finalized video.</param>
/// <param name="Width">Video width in pixels.</param>
/// <param name="Height">Video height in pixels.</param>
/// <param name="HasAudio">True when the take has an audio stream.</param>
/// <param name="CameraPath">The camera file, when a camera was recorded.</param>
/// <param name="Error">What went wrong, when <see cref="Success"/> is false.</param>
public sealed record RecordingOutcome(
    bool Success,
    string? TakeId,
    string? VideoPath,
    double DurationSeconds,
    int Width,
    int Height,
    bool HasAudio,
    string? CameraPath,
    string? Error)
{
    public static RecordingOutcome Fail(string? takeId, string error) =>
        new(false, takeId, null, 0, 0, 0, false, null, error);
}

/// <summary>
/// The recording orchestration: resolve capture devices, create the take, run the recorder,
/// finalize the chunks into video.mp4, probe the result and save the take metadata. The CLI and
/// the desktop app both go through here, so a recording made from either surface is identical.
/// </summary>
public sealed class RecordingService
{
    private readonly ProjectStore _store;
    private readonly ScreenRecorder _recorder;
    private readonly FfmpegExporter _exporter;

    public RecordingService(ProjectStore store, ScreenRecorder? recorder = null, FfmpegExporter? exporter = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _recorder = recorder ?? new ScreenRecorder();
        _exporter = exporter ?? new FfmpegExporter(new ProcessRunner());
    }

    /// <summary>True while a recording is running.</summary>
    public bool IsRecording => _recorder.IsRecording;

    /// <summary>The machine's DirectShow cameras and microphones.</summary>
    public IReadOnlyList<DshowDevice> ListDevices() => _recorder.ListDevices();

    /// <summary>
    /// Creates the take, resolves any missing device names and starts the recorder.
    /// Returns the take id, or throws with a readable message when a requested device does not exist.
    /// </summary>
    public string Start(RecordingSpec spec, string projectId, string title)
    {
        if (IsRecording)
        {
            throw new InvalidOperationException("A recording is already running; stop it first.");
        }

        var project = _store.LoadProject(projectId)
            ?? throw new InvalidOperationException($"Project '{projectId}' not found.");

        var resolved = ResolveDevices(spec);
        var take = _store.CreateTake(project.Id, title);
        var takeDirectory = _store.TakeDirectory(project.Id, take.Id);

        if (!_recorder.Start(resolved, takeDirectory))
        {
            throw new InvalidOperationException("The recorder could not start. Is ffmpeg installed and on PATH?");
        }

        return take.Id;
    }

    /// <summary>Stops the recording gracefully (the current chunk is closed properly).</summary>
    public void Stop(TimeSpan? timeout = null) => _recorder.Stop(timeout);

    /// <summary>Hard-kills the recorder — the recovery path for a hung ffmpeg. Earlier chunks survive.</summary>
    public void Kill() => _recorder.KillRecording();

    /// <summary>Blocks until the recording process exits on its own (its -t limit, or a crash).</summary>
    public void WaitForCompletion() => _recorder.WaitForCompletion();

    /// <summary>
    /// Finalizes a running or finished recording: concatenates the complete chunks into
    /// video.mp4, probes it and saves the take metadata. Safe after a crash — truncated chunks
    /// are detected and skipped.
    /// </summary>
    public RecordingOutcome Finish(string projectId, string takeId)
    {
        var take = _store.LoadTake(projectId, takeId);
        if (take is null)
        {
            return RecordingOutcome.Fail(takeId, $"Take '{takeId}' not found.");
        }

        var takeDirectory = _store.TakeDirectory(projectId, takeId);
        var videoPath = Path.Combine(takeDirectory, "video.mp4");

        var finalize = _recorder.Finalize(takeDirectory, videoPath);
        if (!finalize.Success)
        {
            return RecordingOutcome.Fail(takeId,
                string.IsNullOrEmpty(finalize.StdErr) ? finalize.StdOut : finalize.StdErr.Trim());
        }

        VideoInfo source;
        try
        {
            source = _exporter.Probe(videoPath);
        }
        catch (Exception ex)
        {
            return RecordingOutcome.Fail(takeId, $"The recording was finalized but could not be probed: {ex.Message}");
        }

        take.VideoFile = "video.mp4";
        take.DurationSeconds = source.DurationSeconds ?? 0;
        take.SourceWidth = source.Width;
        take.SourceHeight = source.Height;
        take.HasAudio = source.HasAudio;
        take.Status = TakeStatus.Recorded;

        // camera.mp4 exists only when a camera was recorded; adopt it if the recorder left one.
        var cameraPath = Path.Combine(takeDirectory, "camera.mp4");
        if (File.Exists(cameraPath))
        {
            take.CameraFile = "camera.mp4";
        }

        _store.SaveTake(projectId, take);

        return new RecordingOutcome(true, takeId, videoPath, source.DurationSeconds ?? 0,
            source.Width, source.Height, source.HasAudio, take.CameraFile is not null ? cameraPath : null, null);
    }

    /// <summary>Fills in missing mic/camera device names with the first device of each kind.</summary>
    private RecordingSpec ResolveDevices(RecordingSpec spec)
    {
        var micDevice = spec.MicDevice;
        var cameraDevice = spec.CameraDevice;

        if (spec.RecordMic && micDevice is null && !spec.TestPattern)
        {
            micDevice = FirstDevice(_recorder.ListDevices(), isVideo: false, "microphone");
        }

        if (spec.RecordCamera && cameraDevice is null)
        {
            cameraDevice = FirstDevice(_recorder.ListDevices(), isVideo: true, "camera");
        }

        return spec with { MicDevice = micDevice, CameraDevice = cameraDevice };
    }

    private static string FirstDevice(IReadOnlyList<DshowDevice> devices, bool isVideo, string what)
    {
        foreach (var device in devices)
        {
            if (device.IsVideo == isVideo)
            {
                return device.Name;
            }
        }

        var available = devices.Count == 0
            ? "none found"
            : "available: " + string.Join(", ", devices.Select(d => $"\"{d.Name}\" ({(d.IsVideo ? "video" : "audio")})"));
        throw new InvalidOperationException($"No {what} found. {available}.");
    }
}