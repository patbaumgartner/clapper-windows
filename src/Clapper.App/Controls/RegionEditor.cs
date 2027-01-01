using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PatBaumgartner.Clapper.Core.Domain;

namespace PatBaumgartner.Clapper.App.Controls;

/// <summary>A frame on the video that can be moved and resized; everything around it is dimmed.</summary>
public sealed class RegionEditor : FrameworkElement
{
    private const double Handle = 14;
    private const double Smallest = 0.03;

    public static readonly DependencyProperty RegionProperty = DependencyProperty.Register(
        nameof(Region), typeof(EditRegion), typeof(RegionEditor),
        new FrameworkPropertyMetadata(new EditRegion(0.3, 0.3, 0.4, 0.4),
            FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    private Point _grabbedAt;
    private EditRegion _original;
    private bool _resizing;

    public EditRegion Region
    {
        get => (EditRegion)GetValue(RegionProperty);
        set => SetValue(RegionProperty, value);
    }

    private Rect Frame => new(Region.X * ActualWidth, Region.Y * ActualHeight, Region.Width * ActualWidth, Region.Height * ActualHeight);

    protected override void OnRender(DrawingContext drawingContext)
    {
        var frame = Frame;
        var outside = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(RenderSize)), new RectangleGeometry(frame, 6, 6));
        drawingContext.DrawGeometry(new SolidColorBrush(Color.FromArgb(0x70, 0, 0, 0)), null, outside);
        drawingContext.DrawRoundedRectangle(Brushes.Transparent, new Pen(Brushes.White, 2), frame, 6, 6);
        drawingContext.DrawEllipse(Brushes.White, null, frame.BottomRight, Handle / 2, Handle / 2);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _grabbedAt = e.GetPosition(this);
        _original = Region;
        _resizing = (_grabbedAt - Frame.BottomRight).Length <= Handle;
        if (_resizing || Frame.Contains(_grabbedAt))
        {
            CaptureMouse();
            e.Handled = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var point = e.GetPosition(this);
        if (!IsMouseCaptured)
        {
            Cursor = (point - Frame.BottomRight).Length <= Handle ? Cursors.SizeNWSE : Frame.Contains(point) ? Cursors.SizeAll : Cursors.Arrow;
            return;
        }

        var dx = (point.X - _grabbedAt.X) / ActualWidth;
        var dy = (point.Y - _grabbedAt.Y) / ActualHeight;
        Region = _resizing
            ? _original with
            {
                Width = Math.Clamp(_original.Width + dx, Smallest, 1 - _original.X),
                Height = Math.Clamp(_original.Height + dy, Smallest, 1 - _original.Y),
            }
            : _original with
            {
                X = Math.Clamp(_original.X + dx, 0, 1 - _original.Width),
                Y = Math.Clamp(_original.Y + dy, 0, 1 - _original.Height),
            };
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();
}
