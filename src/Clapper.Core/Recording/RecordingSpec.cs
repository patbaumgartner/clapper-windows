namespace PatBaumgartner.Clapper.Core.Recording;

/// <summary>
/// What to record. The builder turns this into ffmpeg arguments; the recorder runs them.
/// Defaults follow the way Clapper takes are recorded: whole screen, 30 fps, H.264,
/// 15-minute crash-safe chunks.
/// </summary>
public sealed record RecordingSpec
{
    /// <summary>Capture the screen (whole desktop, or one window when <see cref="WindowTitle"/> is set).</summary>
    public bool RecordScreen { get; init; } = true;

    /// <summary>Window title to capture; null means the screen. <see cref="WindowFinder"/> turns it into a <see cref="Region"/>. Windows only.</summary>
    public string? WindowTitle { get; init; }

    /// <summary>
    /// Record a synthetic test pattern instead of the screen (lavfi testsrc2 + tone). Useful for
    /// pipeline tests and CI, where there is no desktop to capture — and nothing private is recorded.
    /// </summary>
    public bool TestPattern { get; init; }

    public int Framerate { get; init; } = 30;

    /// <summary>Part of the desktop to capture, usually one monitor, or a window; null captures everything.</summary>
    public CaptureRegion? Region { get; init; }

    /// <summary>How the screen is read. Chosen per machine by <see cref="CaptureProbe"/>; the default works everywhere.</summary>
    public CaptureMethod Method { get; init; }

    /// <summary>Which output of the graphics card <see cref="CaptureMethod.Gpu"/> reads.</summary>
    public int GpuOutput { get; init; }

    /// <summary>The part of that output to record, counted from its own corner; null records all of it.</summary>
    public CaptureRegion? GpuPart { get; init; }

    /// <summary>Size of the synthetic test pattern in pixels.</summary>
    public int Width { get; init; } = 1280;

    public int Height { get; init; } = 720;

    /// <summary>Which system the capture command is built for.</summary>
    public CapturePlatform Platform { get; init; } = CapturePlatforms.Current;

    /// <summary>
    /// Log which window is in front and how many keys were pressed while recording. Never the keys
    /// themselves. Windows only.
    /// </summary>
    public bool LogActivity { get; init; } = true;

    /// <summary>
    /// Also log where clicks land, so the rough cut can propose zooms onto them. Off unless asked for:
    /// positions say more about you than counts do.
    /// </summary>
    public bool LogClickPositions { get; init; }

    /// <summary>Record the default (or named) microphone as a separate audio input.</summary>
    public bool RecordMic { get; init; }

    /// <summary>Device name of the microphone; null picks the first audio device.</summary>
    public string? MicDevice { get; init; }

    /// <summary>Record what the computer plays: videos, calls, notifications. Mixed with the microphone into one track.</summary>
    public bool RecordSystemSound { get; init; }

    /// <summary>Record the default (or named) camera as its own video file beside the take.</summary>
    public bool RecordCamera { get; init; }

    /// <summary>Device name of the camera; null picks the first video device.</summary>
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

/// <summary>A rectangle of the desktop in physical pixels. The origin is the primary monitor's top left corner.</summary>
public readonly record struct CaptureRegion(int X, int Y, int Width, int Height);

/// <summary>Ways to read the screen on Windows.</summary>
public enum CaptureMethod
{
    /// <summary>gdigrab: works on every PC, but manages only a few frames per second in 4K.</summary>
    Gdi,

    /// <summary>ddagrab: the graphics card copies the picture, the processor encodes it.</summary>
    Gpu,

    /// <summary>ddagrab with the graphics card's own H.264 encoder: full frame rate in 4K, and the PC stays free for you.</summary>
    GpuEncoded,
}

/// <summary>Systems Clapper can record on.</summary>
public enum CapturePlatform
{
    /// <summary>gdigrab for the screen, DirectShow for microphone and camera, WASAPI for what the PC plays.</summary>
    Windows,

    /// <summary>x11grab for the screen, PulseAudio for microphone and system sound, V4L2 for the camera.</summary>
    LinuxX11,

    /// <summary>No screen capture; test patterns and imported videos still work.</summary>
    Unsupported,
}

public static class CapturePlatforms
{
    public static CapturePlatform Current =>
        OperatingSystem.IsWindows() ? CapturePlatform.Windows
        : OperatingSystem.IsLinux() ? CapturePlatform.LinuxX11
        : CapturePlatform.Unsupported;
}

/// <summary>One camera or microphone.</summary>
/// <param name="Name">Device name as ffmpeg spells it (what the capture inputs need).</param>
/// <param name="IsVideo">True for cameras, false for microphones.</param>
public readonly record struct CaptureDevice(string Name, bool IsVideo);