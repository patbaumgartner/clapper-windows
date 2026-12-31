using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Clapper.Core.Recording;

/// <summary>One monitor, numbered the way the user counts them: the primary one is 1.</summary>
public sealed record DisplayInfo(int Number, CaptureRegion Region, bool IsPrimary)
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
        var regions = new List<CaptureRegion>();
        var device = new NativeMethods.DisplayDevice { Size = Marshal.SizeOf<NativeMethods.DisplayDevice>() };
        for (uint index = 0; NativeMethods.EnumDisplayDevices(null, index, ref device, 0); index++)
        {
            var mode = new NativeMethods.DeviceMode { Size = (ushort)Marshal.SizeOf<NativeMethods.DeviceMode>() };
            if ((device.StateFlags & attachedToDesktop) != 0
                && NativeMethods.EnumDisplaySettings(device.DeviceName, currentSettings, ref mode))
            {
                regions.Add(new CaptureRegion(mode.PositionX, mode.PositionY, (int)mode.Width, (int)mode.Height));
            }
        }

        return regions
            .OrderByDescending(IsPrimary)
            .ThenBy(r => r.X)
            .ThenBy(r => r.Y)
            .Select((region, index) => new DisplayInfo(index + 1, region, IsPrimary(region)))
            .ToList();

        static bool IsPrimary(CaptureRegion region) => region is { X: 0, Y: 0 };
    }
}
