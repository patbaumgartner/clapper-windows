namespace Clapper.Core.Recording;

/// <summary>
/// What to record. The builder turns this into ffmpeg arguments; the recorder runs them.
/// Defaults follow the way Clapper takes are recorded: whole screen, 30 fps, H.264,
/// 15-minute crash-safe chunks.
/// </summary>
public sealed record RecordingSpec
{
    /// <summary>Capture the screen (whole desktop, or one window when <see cref="WindowTitle"/> is set).</summary>
    public bool RecordScreen { get; init; } = true;

    /// <summary>Window title to capture; null means the whole desktop. Windows only (gdigrab).</summary>
    public string? WindowTitle { get; init; }

    /// <summary>
    /// Record a synthetic test pattern instead of the screen (lavfi testsrc2 + tone). Useful for
    /// pipeline tests and CI, where there is no desktop to capture — and nothing private is recorded.
    /// </summary>
    public bool TestPattern { get; init; }

    public int Framerate { get; init; } = 30;

    /// <summary>Capture size in pixels; null lets the display decide.</summary>
    public int? Width { get; init; }

    public int? Height { get; init; }

    /// <summary>Record the default (or named) microphone as a separate audio input.</summary>
    public bool RecordMic { get; init; }

    /// <summary>DirectShow name of the microphone; null picks the first audio device.</summary>
    public string? MicDevice { get; init; }

    /// <summary>Record the default (or named) camera as its own video file beside the take.</summary>
    public bool RecordCamera { get; init; }

    /// <summary>DirectShow name of the camera; null picks the first video device.</summary>
    public string? CameraDevice { get; init; }

    public int CameraWidth { get; init; } = 1280;

    public int CameraHeight { get; init; } = 720;

    /// <summary>
    /// Chunk length in seconds. Recordings are written as a sequence of complete MP4 chunks, so a
    /// crash or a killed process only ever loses the chunk being written — everything before it
    /// is on disk and finalizable. 900 s = 15 minutes, per the recording ADR.
    /// </summary>
    public int SegmentSeconds { get; init; } = 900;

    /// <summary>Stop automatically after this many seconds (scripted recordings and tests); null records until stopped.</summary>
    public double? MaxDurationSeconds { get; init; }

    /// <summary>H.264 quality; lower is better and larger. 23 is ffmpeg's x264 default.</summary>
    public int Crf { get; init; } = 23;
}

/// <summary>One DirectShow device as reported by ffmpeg.</summary>
/// <param name="Name">Device name as ffmpeg spells it (what dshow inputs need).</param>
/// <param name="IsVideo">True for cameras, false for microphones.</param>
public readonly record struct DshowDevice(string Name, bool IsVideo);