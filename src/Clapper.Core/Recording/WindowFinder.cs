using System.Runtime.Versioning;

namespace PatBaumgartner.Clapper.Core.Recording;

/// <summary>An open window, as the user sees it in the title bar.</summary>
/// <param name="Handle">Windows' handle of it.</param>
/// <param name="Title">The text in its title bar.</param>
public sealed record OpenWindow(nint Handle, string Title);

/// <summary>
/// Finds the window to record and where it is. Browsers, Office and most other programs paint with the graphics
/// card, and reading such a window directly gives a black picture. So its place on the screen is recorded instead.
/// </summary>
public static class WindowFinder
{
    /// <summary>Smaller than this is a hidden helper window, and graphics cards refuse to encode it.</summary>
    private const int SmallestSide = 128;

    /// <summary>
    /// The best match for what the user typed: the exact title, then one that starts with it, then one that contains
    /// it. Among equals the one further in front wins, but the front window itself comes last: it is
    /// the terminal the command was typed in, and often shows that command in its title.
    /// </summary>
    /// <param name="windows">Open windows, the front one first.</param>
    public static OpenWindow? Match(IReadOnlyList<OpenWindow> windows, string wanted)
    {
        var name = Readable(wanted);
        var candidates = windows.Skip(1).Concat(windows.Take(1)).ToList();
        return candidates.Find(w => Readable(w.Title) == name)
            ?? candidates.Find(w => Readable(w.Title).StartsWith(name, StringComparison.OrdinalIgnoreCase))
            ?? candidates.Find(w => Readable(w.Title).Contains(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Edge puts invisible characters into its title; nobody can type those.</summary>
    private static string Readable(string title) =>
        string.Concat(title.Where(c => char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format)).Trim();

    /// <summary>The part of a window on its monitor, with even sides, because H.264 needs them. Null when too little is left.</summary>
    public static CaptureRegion? Visible(CaptureRegion window, IEnumerable<CaptureRegion> monitors)
    {
        var (centerX, centerY) = (window.X + window.Width / 2, window.Y + window.Height / 2);
        var monitor = monitors.Cast<CaptureRegion?>().FirstOrDefault(m => m is { } r
            && centerX >= r.X && centerX < r.X + r.Width && centerY >= r.Y && centerY < r.Y + r.Height);
        if (monitor is not { } screen)
        {
            return null;
        }

        var (left, top) = (Math.Max(window.X, screen.X), Math.Max(window.Y, screen.Y));
        var width = (Math.Min(window.X + window.Width, screen.X + screen.Width) - left) / 2 * 2;
        var height = (Math.Min(window.Y + window.Height, screen.Y + screen.Height) - top) / 2 * 2;
        return width >= SmallestSide && height >= SmallestSide ? new CaptureRegion(left, top, width, height) : null;
    }

    /// <summary>Brings the window the user named to the front and returns a spec that records its place on the screen.</summary>
    [SupportedOSPlatform("windows")]
    public static RecordingSpec Resolve(RecordingSpec spec)
    {
        if (spec.WindowTitle is not { } wanted)
        {
            return spec;
        }

        // Real pixels, whatever the scaling of each monitor is.
        var previous = NativeMethods.SetThreadDpiAwarenessContext(NativeMethods.PerMonitorAwareV2);
        try
        {
            var windows = All();
            var window = Match(windows, wanted) ?? throw new InvalidOperationException(
                $"No open window is called \"{wanted}\". Open are: {string.Join(", ", windows.Take(10).Select(w => $"\"{w.Title}\""))}");

            if (NativeMethods.IsIconic(window.Handle))
            {
                NativeMethods.ShowWindow(window.Handle, NativeMethods.Restore);
            }

            NativeMethods.SetForegroundWindow(window.Handle);
            Thread.Sleep(400); // until Windows has finished its animation

            return spec with
            {
                WindowTitle = null,
                Region = Visible(AreaOf(window.Handle), Displays.All().Select(d => d.Region))
                    ?? throw new InvalidOperationException($"The window \"{window.Title}\" is too small or outside of the screen."),
            };
        }
        finally
        {
            NativeMethods.SetThreadDpiAwarenessContext(previous);
        }
    }

    /// <summary>All windows with a title that can be seen, the front one first.</summary>
    [SupportedOSPlatform("windows")]
    private static List<OpenWindow> All()
    {
        var windows = new List<OpenWindow>();
        NativeMethods.EnumWindows((window, _) =>
        {
            var buffer = new char[512];
            var title = new string(buffer, 0, NativeMethods.GetWindowTextW(window, buffer, buffer.Length));
            if (title.Length > 0 && NativeMethods.IsWindowVisible(window)
                && (NativeMethods.IsIconic(window) || AreaOf(window) is { Width: >= SmallestSide, Height: >= SmallestSide }))
            {
                windows.Add(new OpenWindow(window, title));
            }

            return true;
        }, 0);
        return windows;
    }

    [SupportedOSPlatform("windows")]
    private static CaptureRegion AreaOf(nint window)
    {
        var origin = default(NativeMethods.Point);
        return NativeMethods.GetClientRect(window, out var client) && NativeMethods.ClientToScreen(window, ref origin)
            ? new CaptureRegion(origin.X, origin.Y, client.Right, client.Bottom)
            : default;
    }
}
