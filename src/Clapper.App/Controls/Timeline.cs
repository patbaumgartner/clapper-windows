using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Clapper.App.ViewModels;
using Clapper.Core.Domain;

namespace Clapper.App.Controls;

/// <summary>
/// The take as one bar: every edit in its color where it happens, a playhead to drag. Decided edits
/// are solid, waiting ones are pale, refused ones are gone.
/// </summary>
public sealed class Timeline : FrameworkElement
{
    private const double BarHeight = 32;
    private const double MarkerHeight = 12;
    private const double LaneHeight = 8;
    private const double Corner = 7;

    private IReadOnlyList<ProposalItem> _items = [];
    private ProposalItem? _selected;
    private double _duration;
    private double _position;
    private (double Start, double End)? _draft;

    public Timeline()
    {
        Height = BarHeight + MarkerHeight + 6;
        Cursor = Cursors.Hand;
        Focusable = true;
    }

    /// <summary>Raised while the user drags the playhead; the value is seconds into the take.</summary>
    public event EventHandler<double>? Seek;

    /// <summary>Raised when the user clicks an edit.</summary>
    public event EventHandler<ProposalItem>? Picked;

    public void Show(IReadOnlyList<ProposalItem> items, ProposalItem? selected, double duration, (double Start, double End)? draft)
    {
        (_items, _selected, _duration, _draft) = (items, selected, duration, draft);
        InvalidateVisual();
    }

    public void MoveTo(double position)
    {
        _position = position;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var bar = new Rect(0, MarkerHeight, ActualWidth, BarHeight);
        drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // the whole height reacts to the mouse
        drawingContext.DrawRoundedRectangle(Find("Fill"), null, bar, Corner, Corner);
        if (_duration <= 0)
        {
            return;
        }

        drawingContext.PushClip(new RectangleGeometry(bar, Corner, Corner));

        // What changes the running time fills the bar; what lies on top of the picture gets its own lane.
        foreach (var item in _items.Where(i => !i.IsRejected && i.Kind != EditKind.Chapter).OrderBy(i => IsOverlay(i.Kind)))
        {
            DrawEdit(drawingContext, item, bar);
        }

        if (_draft is { } draft)
        {
            var area = new Rect(X(draft.Start), bar.Top, Math.Max(3, X(draft.End) - X(draft.Start)), bar.Height);
            drawingContext.DrawRectangle(Find("AccentSoft"), new Pen(Find("Accent"), 2), area);
        }

        drawingContext.Pop();

        foreach (var chapter in _items.Where(i => i is { Kind: EditKind.Chapter, IsRejected: false }))
        {
            drawingContext.PushOpacity(chapter.IsAccepted ? 1 : 0.45);
            drawingContext.DrawEllipse(KindBrushConverter.For(EditKind.Chapter), null, new Point(X(chapter.Start), MarkerHeight / 2 - 1), 4, 4);
            drawingContext.Pop();
        }

        var playhead = X(_position);
        drawingContext.DrawRoundedRectangle(Find("Text"), null, new Rect(playhead - 1.25, MarkerHeight - 4, 2.5, BarHeight + 8), 1.25, 1.25);
        drawingContext.DrawEllipse(Find("Text"), null, new Point(playhead, MarkerHeight - 4), 4.5, 4.5);
    }

    private static bool IsOverlay(EditKind kind) => kind is EditKind.Zoom or EditKind.Blur or EditKind.Title;

    private Rect AreaOf(ProposalItem item, Rect bar)
    {
        var left = X(item.Proposal.Start);
        var width = Math.Max(3, X(item.Proposal.End) - left);
        return IsOverlay(item.Kind)
            ? new Rect(left, bar.Bottom - LaneHeight - 3, width, LaneHeight)
            : new Rect(left, bar.Top, width, bar.Height);
    }

    private void DrawEdit(DrawingContext drawingContext, ProposalItem item, Rect bar)
    {
        var area = AreaOf(item, bar);
        var round = IsOverlay(item.Kind) ? LaneHeight / 2 : 0;
        if (IsOverlay(item.Kind))
        {
            // A rim in the color of the bar keeps it apart from what it lies on.
            drawingContext.DrawRoundedRectangle(Find("Window"), null, Rect.Inflate(area, 2, 2), round + 2, round + 2);
        }

        drawingContext.PushOpacity(item.IsAccepted ? 1 : 0.4);
        drawingContext.DrawRoundedRectangle(KindBrushConverter.For(item.Kind), null, area, round, round);
        drawingContext.Pop();

        if (item == _selected && area is { Width: > 4 })
        {
            drawingContext.DrawRoundedRectangle(null, new Pen(Find("Text"), 2), Rect.Inflate(area, -1, -1), Math.Max(3, round), Math.Max(3, round));
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        CaptureMouse();
        var point = e.GetPosition(this);
        var time = Time(point.X);
        var bar = new Rect(0, MarkerHeight, ActualWidth, BarHeight);
        if (_duration > 0 && _items
                .Where(i => !i.IsRejected && i.Kind != EditKind.Chapter)
                .OrderByDescending(i => IsOverlay(i.Kind)) // the lane on top is hit first
                .FirstOrDefault(i => AreaOf(i, bar).Contains(point)) is { } hit)
        {
            Picked?.Invoke(this, hit);
        }

        Seek?.Invoke(this, time);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured)
        {
            Seek?.Invoke(this, Time(e.GetPosition(this).X));
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        InvalidateVisual();
    }

    private double X(double time) => Math.Clamp(time / _duration, 0, 1) * ActualWidth;

    private double Time(double x) => ActualWidth <= 0 ? 0 : Math.Clamp(x / ActualWidth, 0, 1) * _duration;

    private Brush Find(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;
}
