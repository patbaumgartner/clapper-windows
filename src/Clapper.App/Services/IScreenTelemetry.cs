using System;
using System.Threading;
using System.Threading.Tasks;

namespace Clapper.App.Services;

/// <summary>
/// Provides live telemetry about what is happening on screen and on the keyboard.
/// Implementations use Windows.Graphics.Capture on Windows, and return no events on other platforms.
/// </summary>
public interface IScreenTelemetry
{
    /// <summary>Started recording.</summary>
    event EventHandler<RecordingStartedEventArgs> RecordingStarted;

    /// <summary>Recording stopped. The take folder path is in <see cref="RecordingStoppedEventArgs.TakeFolder"/>.</summary>
    event EventHandler<RecordingStoppedEventArgs> RecordingStopped;

    /// <summary>Raises when a crash is imminent (disk full, mic disconnected, etc.). Shows user-facing warning.</summary>
    event EventHandler<SafetyWarningEventArgs> SafetyWarning;

    /// <summary>Starts a new take. Returns true on success, false if the user cancelled.</summary>
    Task<bool> StartAsync(RecordingOptions options, CancellationToken ct);

    /// <summary>Stops the current take and returns the take ID.</summary>
    Task<string?> StopAsync(CancellationToken ct);
}

public record RecordingOptions
{
    public string TakeId { get; init; } = string.Empty;
    public string VideoPath { get; init; } = string.Empty;
    public string AudioPath { get; init; } = string.Empty;
    public double DurationSeconds { get; init; }
    public bool IncludeCamera { get; init; } = false;
    public int? CameraIndex { get; init; } = null;
    public string? BrandKitPath { get; init; }
}

public record RecordingStartedEventArgs(string TakeId, string VideoPath);
public record RecordingStoppedEventArgs(string TakeId, string VideoPath, double DurationSeconds);

public record SafetyWarningEventArgs(string Message, bool IsBlocking);

/// <summary>
/// Extension point for adding a source of keyboard/mouse events that can be correlated with the video.
/// The VS Code extension implements this to report file:line focus and typed character counts.
/// </summary>
public interface IInputTelemetry
{
    /// <summary>
    /// Emitted when a new event happens. The event is logged to the take's events.jsonl.
    /// </summary>
    event EventHandler<InputEvent> EventAvailable;

    /// <summary>Starts listening for input events.</summary>
    Task StartAsync(string takeId, CancellationToken ct);

    /// <summary>Stops listening and flushes remaining events.</summary>
    Task StopAsync(CancellationToken ct);
}

public enum InputEventKind
{
    Focus,
    Typing,
    Click,
    Command,
}

public record InputEvent(
    string TakeId,
    InputEventKind Kind,
    DateTimeOffset Timestamp,
    double T,
    string? App = null,
    string? WindowTitle = null,
    string? File = null,
    int? Line = null,
    int? CharCount = null,
    int? ClickCount = null,
    string? Command = null,
    int? ExitCode = null,
    long? DurationMs = null);