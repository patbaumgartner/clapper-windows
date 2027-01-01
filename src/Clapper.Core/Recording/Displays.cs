using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PatBaumgartner.Clapper.Core.Recording;

/// <summary>One monitor, numbered the way the user counts them: the primary one is 1.</summary>
/// <param name="Number">Position in the list, starting at 1.</param>
/// <param name="Region">Where the monitor sits on the desktop, in physical pixels.</param>
/// <param name="IsPrimary">True for the monitor with the taskbar.</param>
/// <param name="DeviceName">Windows' own name, such as "\\.\DISPLAY1".</param>
public sealed record DisplayInfo(int Number, CaptureRegion Region, bool IsPrimary, string DeviceName = "")
{
    public override string ToString() =>
        $"Display {Number} ({Region.Width} × {Region.Height}{(IsPrimary ? ", main" : string.Empty)})";
}

/// <summary>
/// The connected monitors. On Windows, capturing "the desktop" means all monitors side by side in one
/// very wide video, which is hardly ever what a tutorial needs, so recordings pick one monitor.
/// </summary>
public static class Displays
{
    /// <summary>All monitors, the primary one first. Empty where Clapper cannot tell; capture then takes everything.</summary>
    public static IReadOnlyList<DisplayInfo> All() =>
        OperatingSystem.IsWindows() ? ReadWindowsDisplays() : [];

    [SupportedOSPlatform("windows")]
    private static List<DisplayInfo> ReadWindowsDisplays()
    {
        const int currentSettings = -1;
        const int attachedToDesktop = 1;

        // Display settings report physical pixels whatever the scaling of each monitor is,
        // and that is the coordinate system gdigrab captures in.
        var monitors = new List<(CaptureRegion Region, string Name)>();
        var device = new NativeMethods.DisplayDevice { Size = Marshal.SizeOf<NativeMethods.DisplayDevice>() };
        for (uint index = 0; NativeMethods.EnumDisplayDevices(null, index, ref device, 0); index++)
        {
            var mode = new NativeMethods.DeviceMode { Size = (ushort)Marshal.SizeOf<NativeMethods.DeviceMode>() };
            if ((device.StateFlags & attachedToDesktop) != 0
                && NativeMethods.EnumDisplaySettings(device.DeviceName, currentSettings, ref mode))
            {
                monitors.Add((new CaptureRegion(mode.PositionX, mode.PositionY, (int)mode.Width, (int)mode.Height), device.DeviceName));
            }
        }

        return monitors
            .OrderByDescending(m => IsPrimary(m.Region))
            .ThenBy(m => m.Region.X)
            .ThenBy(m => m.Region.Y)
            .Select((m, index) => new DisplayInfo(index + 1, m.Region, IsPrimary(m.Region), m.Name))
            .ToList();

        static bool IsPrimary(CaptureRegion region) => region is { X: 0, Y: 0 };
    }
}
