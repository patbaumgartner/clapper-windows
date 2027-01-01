using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PatBaumgartner.Clapper.Core.Editing;

namespace PatBaumgartner.Clapper.App.Controls;

/// <summary>
/// The person on top of the screen: a round picture to take hold of and move, a dot on its edge to
/// resize it, or the whole frame. One player feeds both, so they can fade into each other.
/// </summary>
public sealed class CameraView : FrameworkElement
{
    private const double HandleRadius = 7;
    private const double HandleReach = 14;
    private const double DragThreshold = 3;

    private readonly MediaPlayer _player = new() { IsMuted = true, ScrubbingEnabled = true };

    /// <summary>A player shows no picture until it has run for a moment; a seek alone leaves it black.</summary>
    private readonly DispatcherTimer _warmUp = new() { Interval = TimeSpan.FromMilliseconds(150) };

    private TimeSpan _position;
    private bool _isPlaying;
    private CameraCircle _circle;
    private double _full;
    private bool _isOpen;
    private bool _isHovered;
    private Drag? _drag;

    private sealed record Drag(Point From, CameraCircle Original, CameraCircle Now, bool Resizes, bool HasMoved);

    public CameraView()
    {
        _player.MediaOpened += (_, _) =>
        {
            _player.Play();
            _player.Pause();
            _warmUp.Start();
            InvalidateVisual();
        };
        _warmUp.Tick += (_, _) =>
        {
            _warmUp.Stop();
            if (!_isPlaying)
            {
                _player.Pause();
                _player.Position = _position;
            }
        };
        ClipToBounds = true;
    }

    /// <summary>Raised when the user takes hold of the camera.</summary>
    public event EventHandler? Grabbed;

    /// <summary>Raised when the user let go of it somewhere else, in pixels of this view.</summary>
    public event EventHandler<CameraCircle>? Placed;

    public TimeSpan Position
    {
        set
        {
            _position = value;
            _player.Position = value;
        }
    }

    public double SpeedRatio { set => _player.SpeedRatio = value; }

    public void Open(string? path)
    {
        CancelDrag();
        _player.Close();
        _warmUp.Stop();
        _isPlaying = false;
        _isOpen = path is not null;
        if (path is not null)
        {
            _player.Open(new Uri(path));
            _player.Play(); // until the first picture is there
        }

        InvalidateVisual();
    }

    public void Play()
    {
        _isPlaying = true;
        _player.Play();
    }

    public void Pause()
    {
        _isPlaying = false;
        _player.Pause();
    }

    /// <summary>Puts the camera where the track says it is.</summary>
    /// <param name="circle">The round picture; a size of zero is not there.</param>
    /// <param name="full">How much of the full camera is visible, 0 to 1.</param>
    public void Show(CameraCircle circle, double full)
    {
        if (circle != _circle || Math.Abs(full - _full) > 0.001)
        {
            (_circle, _full) = (circle, full);
            InvalidateVisual();
        }
    }

    private CameraCircle Shown => _drag?.Now ?? _circle;

    private bool CanGrab => _isOpen && _full < 0.5 && _circle.Size > 4;

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (!_isOpen)
        {
            return;
        }

        var (x, y, size) = Shown;
        if (size > 2)
        {
            var center = new Point(x, y);
            var radius = size / 2;
            drawingContext.PushClip(new EllipseGeometry(center, radius, radius));
            drawingContext.DrawVideo(_player, Cover(new Rect(x - radius, y - radius, size, size)));
            drawingContext.Pop();
            var ring = Math.Max(1.5, size * 0.02);
            drawingContext.DrawEllipse(null, new Pen(Brushes.White, ring), center, radius - ring / 2, radius - ring / 2);

            if ((_isHovered || _drag is not null) && CanGrab)
            {
                drawingContext.DrawEllipse(Brushes.White, new Pen(TryFindResource("Accent") as Brush, 2), Handle(Shown), HandleRadius, HandleRadius);
            }
        }

        if (_full > 0)
        {
            drawingContext.PushOpacity(_full);
            drawingContext.DrawVideo(_player, Cover(new Rect(RenderSize)));
            drawingContext.Pop();
        }
    }

    /// <summary>The picture of the camera, large enough to fill the area without bars.</summary>
    private Rect Cover(Rect area)
    {
        if (_player.NaturalVideoWidth == 0 || _player.NaturalVideoHeight == 0)
        {
            return area;
        }

        var scale = Math.Max(area.Width / _player.NaturalVideoWidth, area.Height / _player.NaturalVideoHeight);
        var (width, height) = (_player.NaturalVideoWidth * scale, _player.NaturalVideoHeight * scale);
        return new Rect(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);
    }

    private static Point Handle(CameraCircle circle)
    {
        var reach = circle.Size / 2 * Math.Sqrt(0.5);
        return new Point(circle.CenterX + reach, circle.CenterY + reach);
    }

    /// <summary>Only the camera itself reacts; a click next to it reaches the video.</summary>
    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters)
    {
        var point = hitTestParameters.HitPoint;
        return CanGrab && (IsOnHandle(point) || (point - new Point(_circle.CenterX, _circle.CenterY)).Length <= _circle.Size / 2)
            ? new PointHitTestResult(this, point)
            : null;
    }

    private bool IsOnHandle(Point point) => (point - Handle(_circle)).Length <= HandleReach;

    // ---------------------------------------------------------------- dragging

    internal void BeginDrag(Point point)
    {
        _drag = new Drag(point, _circle, _circle, IsOnHandle(point), HasMoved: false);
        Grabbed?.Invoke(this, EventArgs.Empty);
    }

    internal void DragTo(Point point)
    {
        if (_drag is not { } drag)
        {
            return;
        }

        var way = point - drag.From;
        if (!drag.HasMoved && way.Length < DragThreshold)
        {
            return;
        }

        var (x, y, size) = drag.Original;
        if (drag.Resizes)
        {
            var shortSide = Math.Min(ActualWidth, ActualHeight);
            size = Math.Clamp(2 * (point - new Point(x, y)).Length, shortSide * CameraTrack.SmallestSize, shortSide);
        }
        else
        {
            (x, y) = (x + way.X, y + way.Y);
        }

        _drag = drag with { Now = new CameraCircle(Inside(x, size, ActualWidth), Inside(y, size, ActualHeight), size), HasMoved = true };
        InvalidateVisual();

        static double Inside(double center, double size, double length) => Math.Clamp(center, size / 2, Math.Max(size / 2, length - size / 2));
    }

    internal void EndDrag()
    {
        if (_drag is not { } drag)
        {
            return;
        }

        _drag = null;
        if (drag.HasMoved)
        {
            _circle = drag.Now; // stays there until the plan is compiled again
            Placed?.Invoke(this, drag.Now);
        }

        InvalidateVisual();
    }

    /// <summary>Lets go without changing anything. False when nothing was being dragged.</summary>
    public bool CancelDrag()
    {
        if (_drag is null)
        {
            return false;
        }

        _drag = null;
        ReleaseMouseCapture();
        InvalidateVisual();
        return true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        e.Handled = true;
        CaptureMouse();
        BeginDrag(e.GetPosition(this));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var point = e.GetPosition(this);
        if (_drag is null)
        {
            Cursor = IsOnHandle(point) ? Cursors.SizeNWSE : Cursors.SizeAll;
        }
        else
        {
            DragTo(point);
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        EndDrag();
        ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) => CancelDrag();

    protected override void OnMouseEnter(MouseEventArgs e) => Hover(true);

    protected override void OnMouseLeave(MouseEventArgs e) => Hover(false);

    private void Hover(bool isHovered)
    {
        _isHovered = isHovered;
        InvalidateVisual();
    }
}
