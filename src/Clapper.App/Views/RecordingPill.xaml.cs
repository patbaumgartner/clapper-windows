using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using PatBaumgartner.Clapper.App.ViewModels;

namespace PatBaumgartner.Clapper.App.Views;

/// <summary>
/// The control that stays on top while recording. Windows leaves it out of every screen capture, so
/// it can sit anywhere without ending up in the video.
/// </summary>
public partial class RecordingPill : Window
{
    private const uint ExcludeFromCapture = 0x11;
    private const uint ControlShift = 0x0002 | 0x0004;
    private const int HotkeyMessage = 0x0312;
    private const uint F7 = 0x76;

    private nint _handle;

    public RecordingPill()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - ActualWidth) / 2;
            Top = SystemParameters.WorkArea.Bottom - ActualHeight - 12;
        };
    }

    private RecordingViewModel Recording => (RecordingViewModel)DataContext;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _handle = new WindowInteropHelper(this).Handle;
        _ = SetWindowDisplayAffinity(_handle, ExcludeFromCapture);

        // F7 chapter, F8 slip, F9 stop. A combination another program owns is simply not available.
        for (var offset = 0; offset < 3; offset++)
        {
            _ = RegisterHotKey(_handle, offset, ControlShift, F7 + (uint)offset);
        }

        HwndSource.FromHwnd(_handle)?.AddHook(OnMessage);
    }

    private nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == HotkeyMessage)
        {
            var command = wParam switch { 0 => Recording.ChapterCommand, 1 => Recording.RetakeCommand, _ => Recording.StopCommand };
            command.Execute(null);
            handled = true;
        }

        return 0;
    }

    protected override void OnClosed(EventArgs e)
    {
        for (var offset = 0; offset < 3; offset++)
        {
            _ = UnregisterHotKey(_handle, offset);
        }

        base.OnClosed(e);
    }

    private void Drag(object sender, MouseButtonEventArgs e) => DragMove();

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(nint window, int id);
}
