using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Export;
using PatBaumgartner.Clapper.Core.Runtime;
using PatBaumgartner.Clapper.Core.Storage;

namespace PatBaumgartner.Clapper.Core.Recording;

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
/// <param name="Warning">What is missing from a take that was saved all the same.</param>
public sealed record RecordingOutcome(
    bool Success,
    string? TakeId,
    string? VideoPath,
    double DurationSeconds,
    int Width,
    int Height,
    bool HasAudio,
    string? CameraPath,
    string? Error,
    string? Warning = null)
{
    public static RecordingOutcome Fail(string? takeId, string error) =>
        new(false, takeId, null, 0, 0, 0, false, null, error);
}

/// <summary>
/// The recording orchestration: resolve capture devices, create the take, run the recorder,
/// finalize the chunks into video.mp4, probe the result and save the take metadata. The CLI and
/// the desktop app both go through here, so a recording made from either surface is identical.
/// </summary>
public sealed class RecordingService : IDisposable
{
    private readonly ProjectStore _store;
    private readonly ScreenRecorder _recorder;
    private readonly FfmpegExporter _exporter;
    private ActivityLogger? _activity;

    public RecordingService(ProjectStore store, ScreenRecorder? recorder = null, FfmpegExporter? exporter = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _recorder = recorder ?? new ScreenRecorder();
        _exporter = exporter ?? new FfmpegExporter(new ProcessRunner());
    }

    /// <summary>True while a recording is running.</summary>
    public bool IsRecording => _recorder.IsRecording;

    /// <summary>The machine's cameras and microphones.</summary>
    public IReadOnlyList<CaptureDevice> ListDevices() => _recorder.ListDevices();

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

        try
        {
            _recorder.Start(resolved, _store.TakeDirectory(project.Id, take.Id));
        }
        catch
        {
            _store.DeleteTake(project.Id, take.Id); // nothing was recorded; do not leave an empty take behind
            throw;
        }

        if (OperatingSystem.IsWindows() && resolved is { LogActivity: true, TestPattern: false })
        {
            _activity = new ActivityLogger(_store.OpenEventLog(project.Id, take.Id), take.StartedAt, resolved);
        }

        return take.Id;
    }

    /// <summary>Logs something the user marked while recording, at this very moment.</summary>
    public void Mark(string projectId, string takeId, string label, string? text)
    {
        var now = DateTimeOffset.UtcNow;
        var startedAt = _store.LoadTake(projectId, takeId)?.StartedAt ?? now;
        _store.OpenEventLog(projectId, takeId).Append(new EventRecord
        {
            At = now,
            T = Math.Round(Math.Max(0, (now - startedAt).TotalSeconds), 3),
            Kind = EventKind.Marker,
            Label = label,
            Text = text,
        });
    }

    /// <summary>
    /// Takes whose recording never finished: the app or the PC went down in the middle.
    /// Recently written ones are left alone, because another window may still be recording them.
    /// </summary>
    public static IReadOnlyList<TakeMeta> FindInterrupted(ProjectStore store, string projectId, TimeSpan? quietFor = null)
    {
        var quietSince = DateTime.UtcNow - (quietFor ?? TimeSpan.FromMinutes(1));
        return store.ListTakes(projectId)
            .Where(t => string.IsNullOrEmpty(t.VideoFile))
            .Where(t =>
            {
                var chunks = ScreenRecorder.ListChunks(store.TakeDirectory(projectId, t.Id));
                return chunks.Count > 0 && chunks.All(c => File.GetLastWriteTimeUtc(c) <= quietSince);
            })
            .ToList();
    }

    /// <summary>Stops the recording gracefully (the current chunk is closed properly).</summary>
    public void Stop(TimeSpan? timeout = null)
    {
        StopActivityLog();
        _recorder.Stop(timeout);
    }

    private void StopActivityLog()
    {
        if (OperatingSystem.IsWindows())
        {
            _activity?.Dispose();
        }

        _activity = null;
    }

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
        StopActivityLog();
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
            var reason = string.IsNullOrEmpty(finalize.StdErr) ? finalize.StdOut : finalize.StdErr.Trim();
            return RecordingOutcome.Fail(takeId, _recorder.ErrorSummary() is { Length: > 0 } said ? $"{reason} ffmpeg says: {said}" : reason);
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

        take.ApplyVideo("video.mp4", source);
        take.Status = TakeStatus.Recorded;

        // A camera that failed half way costs the bubble, not the take.
        var cameraPath = Path.Combine(takeDirectory, "camera.mp4");
        if (ScreenRecorder.ListChunks(takeDirectory, "camera").Count > 0
            && _recorder.Finalize(takeDirectory, cameraPath, "camera").Success)
        {
            take.CameraFile = "camera.mp4";
        }

        _store.SaveTake(projectId, take);

        // The capture ended at a known moment and has a known length, so its start is known too.
        if (_recorder.StoppedAt is { } stoppedAt && take.DurationSeconds > 0)
        {
            _store.AlignStart(projectId, take, stoppedAt - TimeSpan.FromSeconds(take.DurationSeconds));
        }

        return new RecordingOutcome(true, takeId, videoPath, source.DurationSeconds ?? 0,
            source.Width, source.Height, source.HasAudio, take.CameraFile is not null ? cameraPath : null, null, _recorder.TakeWarning());
    }

    public void Dispose()
    {
        StopActivityLog();
        _recorder.Dispose();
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

        if (OperatingSystem.IsWindows() && !spec.TestPattern)
        {
            spec = WindowFinder.Resolve(spec);
        }

        return _recorder.ChooseMethod(spec with { MicDevice = micDevice, CameraDevice = cameraDevice });
    }

    private static string FirstDevice(IReadOnlyList<CaptureDevice> devices, bool isVideo, string what)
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