using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Clapper.Core.Domain;
using Clapper.Core.Logging;

namespace Clapper.Core.Recording;

/// <summary>
/// Fills the event log while a recording runs: which window is in front, how many keys were pressed,
/// and, when the user asked for it, where clicks landed.
///
/// Privacy is in the code, not in a promise: the keyboard callback counts and never looks at which key
/// it was. Window titles pass through the secret masker like every other text.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ActivityLogger : IDisposable
{
    private const int PollMilliseconds = 500;
    private const double TypingBucketSeconds = 5;

    private readonly EventLogWriter _log;
    private readonly DateTimeOffset _startedAt;
    private readonly RecordingSpec _spec;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private uint _threadId;

    private int _keyCount;
    private DateTimeOffset _firstKeyAt;
    private (string App, string Title) _lastFocus;

    public ActivityLogger(EventLogWriter log, DateTimeOffset startedAt, RecordingSpec spec)
    {
        _log = log;
        _startedAt = startedAt;
        _spec = spec;

        // Low-level hooks call back on the thread that installed them, and only while it pumps messages.
        _thread = new Thread(Run) { IsBackground = true, Name = "Clapper activity log" };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
    }

    private void Run()
    {
        NativeMethods.SetThreadDpiAwarenessContext(NativeMethods.PerMonitorAwareV2);
        _threadId = NativeMethods.GetCurrentThreadId();

        // Kept in locals so the garbage collector does not take the callbacks while Windows still calls them.
        NativeMethods.HookCallback onKey = OnKey;
        NativeMethods.HookCallback onMouse = OnMouse;
        var keyHook = NativeMethods.SetWindowsHookExW(NativeMethods.KeyboardHook, onKey, 0, 0);
        var mouseHook = _spec.LogClickPositions
            ? NativeMethods.SetWindowsHookExW(NativeMethods.MouseHook, onMouse, 0, 0)
            : 0;
        NativeMethods.SetTimer(0, 0, PollMilliseconds, 0);
        LogFocusChange();
        _ready.Set();

        while (NativeMethods.GetMessageW(out var message, 0, 0, 0) > 0)
        {
            if (message.Id == NativeMethods.TimerMessage)
            {
                LogFocusChange();
                FlushTyping(onlyFullBuckets: true);
            }
        }

        FlushTyping(onlyFullBuckets: false);
        NativeMethods.UnhookWindowsHookEx(keyHook);
        if (mouseHook != 0)
        {
            NativeMethods.UnhookWindowsHookEx(mouseHook);
        }

        GC.KeepAlive(onKey);
        GC.KeepAlive(onMouse);
    }

    private nint OnKey(int code, nint message, nint data)
    {
        if (code >= 0 && message is NativeMethods.KeyDown or NativeMethods.SystemKeyDown)
        {
            if (_keyCount++ == 0)
            {
                _firstKeyAt = DateTimeOffset.UtcNow;
            }
        }

        return NativeMethods.CallNextHookEx(0, code, message, data);
    }

    private nint OnMouse(int code, nint message, nint data)
    {
        if (code >= 0 && message == NativeMethods.LeftButtonDown
            && PositionInFrame(Marshal.PtrToStructure<NativeMethods.Point>(data)) is var (x, y))
        {
            Append(new EventRecord { Kind = EventKind.Click, Count = 1, X = x, Y = y });
        }

        return NativeMethods.CallNextHookEx(0, code, message, data);
    }

    /// <summary>The click as a fraction of the recorded frame, or null when it landed outside of it.</summary>
    private (double X, double Y)? PositionInFrame(NativeMethods.Point point)
    {
        if (CapturedArea() is not { Width: > 0, Height: > 0 } area)
        {
            return null;
        }

        var x = (double)(point.X - area.X) / area.Width;
        var y = (double)(point.Y - area.Y) / area.Height;
        return x is >= 0 and <= 1 && y is >= 0 and <= 1 ? (Math.Round(x, 4), Math.Round(y, 4)) : null;
    }

    private CaptureRegion? CapturedArea()
    {
        if (_spec.WindowTitle is not { } title)
        {
            return _spec.Region;
        }

        // Looked up for every click, because a window can move while it is being recorded.
        var window = NativeMethods.FindWindowW(null, title);
        var origin = default(NativeMethods.Point);
        return window != 0
            && NativeMethods.GetClientRect(window, out var client)
            && NativeMethods.ClientToScreen(window, ref origin)
                ? new CaptureRegion(origin.X, origin.Y, client.Right, client.Bottom)
                : null;
    }

    private void LogFocusChange()
    {
        var window = NativeMethods.GetForegroundWindow();
        if (window == 0)
        {
            return;
        }

        var buffer = new char[512];
        var title = new string(buffer, 0, NativeMethods.GetWindowTextW(window, buffer, buffer.Length));
        if (NativeMethods.GetWindowThreadProcessId(window, out var processId) == 0 || processId == Environment.ProcessId)
        {
            return; // Clapper's own windows are not part of the story.
        }

        var focus = (ProcessName((int)processId), title);
        if (focus == _lastFocus)
        {
            return;
        }

        _lastFocus = focus;
        Append(new EventRecord { Kind = EventKind.Focus, App = focus.Item1, WindowTitle = title });
    }

    private static string ProcessName(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return "unknown"; // Closed between the two calls.
        }
    }

    private void FlushTyping(bool onlyFullBuckets)
    {
        if (_keyCount == 0
            || (onlyFullBuckets && (DateTimeOffset.UtcNow - _firstKeyAt).TotalSeconds < TypingBucketSeconds))
        {
            return;
        }

        Append(new EventRecord { Kind = EventKind.Typing, CharCount = _keyCount }, _firstKeyAt);
        _keyCount = 0;
    }

    private void Append(EventRecord record, DateTimeOffset? at = null)
    {
        var when = at ?? DateTimeOffset.UtcNow;
        try
        {
            _log.Append(record with { At = when, T = Math.Round(Math.Max(0, (when - _startedAt).TotalSeconds), 3) });
        }
        catch (IOException)
        {
            // A lost log line must never take the recording, or the user's keyboard, down with it.
        }
    }

    public void Dispose()
    {
        if (_thread.IsAlive)
        {
            NativeMethods.PostThreadMessageW(_threadId, NativeMethods.QuitMessage, 0, 0);
            _thread.Join(TimeSpan.FromSeconds(3));
        }

        _ready.Dispose();
    }
}
