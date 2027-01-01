using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace PatBaumgartner.Clapper.App;

/// <summary>Follows the light or dark setting of Windows, title bars included, also while the app runs.</summary>
public static class ThemeManager
{
    private const int UseImmersiveDarkMode = 20;
    private const int CaptionColor = 35;

    private static Application? _application;

    public static bool IsDark { get; private set; }

    public static void Start(Application application)
    {
        _application = application;
        Apply();
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General && ReadIsDark() != IsDark)
            {
                application.Dispatcher.Invoke(Apply);
            }
        };
    }

    private static void Apply()
    {
        IsDark = ReadIsDark();
        _application!.Resources.MergedDictionaries[0] = new ResourceDictionary
        {
            Source = new Uri($"Themes/{(IsDark ? "Dark" : "Light")}.xaml", UriKind.Relative),
        };

        foreach (Window window in _application.Windows)
        {
            StyleTitleBar(window);
        }
    }

    /// <summary>Lets the title bar take the color of the window, so both read as one surface (Windows 11).</summary>
    public static void StyleTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0 || window.TryFindResource("Window") is not SolidColorBrush { Color: var color })
        {
            return;
        }

        var dark = IsDark ? 1 : 0;
        var caption = color.R | (color.G << 8) | (color.B << 16);

        // Older Windows versions do not know these attributes and answer with an error, which is fine.
        _ = DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref dark, sizeof(int));
        _ = DwmSetWindowAttribute(handle, CaptionColor, ref caption, sizeof(int));
    }

    private static bool ReadIsDark() =>
        Environment.GetEnvironmentVariable("CLAPPER_THEME") is { Length: > 0 } forced
            ? string.Equals(forced, "dark", StringComparison.OrdinalIgnoreCase)
            : Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
