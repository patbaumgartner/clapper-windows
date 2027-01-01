using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using PatBaumgartner.Clapper.Core.Runtime;

namespace PatBaumgartner.Clapper.Core.Recording;

/// <summary>
/// Finds the fastest way to read a monitor. Whether the graphics card can do it depends on the
/// driver, the ffmpeg build and which card a monitor is plugged into, so it is tried, not guessed:
/// a few frames through the real pipeline take well under a second, and the answer is remembered.
/// </summary>
public static class CaptureProbe
{
    private static readonly ConcurrentDictionary<(string Ffmpeg, int Output, int Width, int Height), CaptureMethod> Known = new();

    public static RecordingSpec Choose(RecordingSpec spec, IProcessRunner runner, string ffmpeg)
    {
        if (!OperatingSystem.IsWindows()
            || spec is not { Platform: CapturePlatform.Windows, TestPattern: false, WindowTitle: null, Region: { } region }
            || Displays.All().FirstOrDefault(d => Contains(d.Region, region)) is not { } display
            || GpuOutputOf(display.DeviceName) is not { } output)
        {
            return spec;
        }

        spec = spec with
        {
            GpuOutput = output,
            GpuPart = region == display.Region ? null : region with { X = region.X - display.Region.X, Y = region.Y - display.Region.Y },
        };
        var method = Known.GetOrAdd((ffmpeg, output, region.Width, region.Height), _ =>
            new[] { CaptureMethod.GpuEncoded, CaptureMethod.Gpu }
                .FirstOrDefault(m => Works(spec with { Method = m }, runner, ffmpeg)));
        return spec with { Method = method };
    }

    private static bool Contains(CaptureRegion outer, CaptureRegion inner) =>
        inner.X >= outer.X && inner.Y >= outer.Y
        && inner.X + inner.Width <= outer.X + outer.Width && inner.Y + inner.Height <= outer.Y + outer.Height;

    private static bool Works(RecordingSpec spec, IProcessRunner runner, string ffmpeg) =>
        runner.Run(ffmpeg, RecordingCommandBuilder.BuildProbeArguments(spec), timeout: TimeSpan.FromSeconds(10)).Success;

    /// <summary>
    /// ddagrab counts the outputs of the first graphics card, in an order of its own. The monitor is
    /// found by its device name; null when it hangs on another card.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static int? GpuOutputOf(string deviceName)
    {
        var factoryId = typeof(IDxgiFactory).GUID;
        if (CreateDXGIFactory(ref factoryId, out var factory) != 0 || factory.EnumAdapters(0, out var adapter) != 0)
        {
            return null;
        }

        for (uint index = 0; adapter.EnumOutputs(index, out var output) == 0; index++)
        {
            if (output.GetDesc(out var description) == 0 && description.DeviceName == deviceName)
            {
                return (int)index;
            }
        }

        return null;
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory(ref Guid id, out IDxgiFactory factory);

    // Only the methods in front of the ones needed are declared; COM finds methods by position.
    [ComImport, Guid("7b7166ec-21c7-44ae-b21a-c9ae321ae369"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDxgiFactory
    {
        void SetPrivateData();
        void SetPrivateDataInterface();
        void GetPrivateData();
        void GetParent();

        [PreserveSig]
        int EnumAdapters(uint index, out IDxgiAdapter adapter);
    }

    [ComImport, Guid("2411e7e1-12ac-4ccf-bd14-9798e8534dc0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDxgiAdapter
    {
        void SetPrivateData();
        void SetPrivateDataInterface();
        void GetPrivateData();
        void GetParent();

        [PreserveSig]
        int EnumOutputs(uint index, out IDxgiOutput output);
    }

    [ComImport, Guid("ae02eedb-c735-4690-8d52-5a8dc20213aa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDxgiOutput
    {
        void SetPrivateData();
        void SetPrivateDataInterface();
        void GetPrivateData();
        void GetParent();

        [PreserveSig]
        int GetDesc(out OutputDescription description);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OutputDescription
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;

        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
        public int IsAttached;
        public int Rotation;
        public nint Monitor;
    }
}
