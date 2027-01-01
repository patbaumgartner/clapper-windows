using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using PatBaumgartner.Clapper.Core.Domain;

namespace PatBaumgartner.Clapper.App;

/// <summary>True becomes Collapsed: the opposite of WPF's own converter.</summary>
public sealed class HideConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>One color per kind of edit, the same on cards and on the timeline.</summary>
public sealed class KindBrushConverter : IValueConverter
{
    private static readonly Dictionary<EditKind, Brush> Brushes = new()
    {
        [EditKind.Cut] = Frozen(0xFF, 0x45, 0x3A),
        [EditKind.SpeedUp] = Frozen(0xFF, 0x9F, 0x0A),
        [EditKind.Zoom] = Frozen(0x0A, 0x84, 0xFF),
        [EditKind.Blur] = Frozen(0xAF, 0x52, 0xDE),
        [EditKind.Title] = Frozen(0xE0, 0x62, 0xA4),
        [EditKind.Camera] = Frozen(0x00, 0xAF, 0xE1),
        [EditKind.Chapter] = Frozen(0x34, 0xC7, 0x59),
    };

    public static Brush For(EditKind kind) => Brushes[kind];

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is EditKind kind ? For(kind) : DependencyProperty.UnsetValue;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static SolidColorBrush Frozen(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }
}
