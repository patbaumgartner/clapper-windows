using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PatBaumgartner.Clapper.App.ViewModels;
using PatBaumgartner.Clapper.Core.Domain;

namespace PatBaumgartner.Clapper.App.Controls;

/// <summary>An edit and where the user dragged it to.</summary>
public sealed record EditMove(ProposalItem Item, double Start, double End);

/// <summary>
/// The take as one bar: every edit in its color where it happens, a playhead to drag. Decided edits
/// are solid, waiting ones are pale, refused ones are gone. The edges of the selected edit can be
/// dragged, and so can the dot of a chapter.
/// </summary>
public sealed class Timeline : FrameworkElement
{
    private const double BarHeight = 32;
    private const double MarkerHeight = 12;
    private const double LaneHeight = 8;
    private const double Corner = 7;
    private const double GripReach = 6;
    private const double DotReach = 8;

    private IReadOnlyList<ProposalItem> _items = [];
    private ProposalItem? _selected;
    private double _duration;
    private double _position;
    private (double Start, double End)? _draft;
    private Drag? _drag;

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

    /// <summary>Raised when the user let go of an edge or a chapter.</summary>
    public event EventHandler<EditMove>? Moved;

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

        foreach (var chapter in Chapters)
        {
            var isSelected = chapter.Id == _selected?.Id;
            drawingContext.PushOpacity(chapter.IsAccepted || isSelected ? 1 : 0.45);
            drawingContext.DrawEllipse(KindBrushConverter.For(EditKind.Chapter), isSelected ? new Pen(Find("Text"), 1.5) : null,
                new Point(X(RangeOf(chapter).Start), MarkerHeight / 2 - 1), 4, 4);
            drawingContext.Pop();
        }

        var playhead = X(_position);
        drawingContext.DrawRoundedRectangle(Find("Text"), null, new Rect(playhead - 1.25, MarkerHeight - 4, 2.5, BarHeight + 8), 1.25, 1.25);
        drawingContext.DrawEllipse(Find("Text"), null, new Point(playhead, MarkerHeight - 4), 4.5, 4.5);
    }

    private IEnumerable<ProposalItem> Chapters => _items.Where(i => i is { Kind: EditKind.Chapter, IsRejected: false });

    private static bool IsOverlay(EditKind kind) => kind is EditKind.Zoom or EditKind.Blur or EditKind.Title or EditKind.Camera;

    private Rect AreaOf(ProposalItem item, Rect bar)
    {
        var (start, end) = RangeOf(item);
        var left = X(start);
        var width = Math.Max(3, X(end) - left);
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

        if (item.Id == _selected?.Id && area is { Width: > 4 })
        {
            drawingContext.DrawRoundedRectangle(null, new Pen(Find("Text"), 2), Rect.Inflate(area, -1, -1), Math.Max(3, round), Math.Max(3, round));
            if (area.Width > 18 && !IsOverlay(item.Kind))
            {
                foreach (var x in new[] { area.Left + 5, area.Right - 5 }) // something to hold on to
                {
                    drawingContext.DrawRoundedRectangle(Find("Text"), null, new Rect(x - 1, area.Top + 10, 2, area.Height - 20), 1, 1);
                }
            }
        }
    }

    // ---------------------------------------------------------------- dragging

    private enum Grip
    {
        Start,
        End,
        Chapter,
    }

    private sealed record Drag(ProposalItem Item, Grip Grip, double Start, double End);

    /// <summary>Where an edit is, or where it would be if the user let go now.</summary>
    private (double Start, double End) RangeOf(ProposalItem item) =>
        _drag is { } drag && drag.Item.Id == item.Id ? (drag.Start, drag.End) : (item.Proposal.Start, item.Proposal.End);

    private (ProposalItem Item, Grip Grip)? GripAt(Point point)
    {
        if (_duration <= 0)
        {
            return null;
        }

        if (point.Y < MarkerHeight)
        {
            return Chapters
                .Where(c => Math.Abs(X(c.Start) - point.X) <= DotReach)
                .OrderBy(c => Math.Abs(X(c.Start) - point.X))
                .Select(c => ((ProposalItem, Grip)?)(c, Grip.Chapter))
                .FirstOrDefault();
        }

        if (_selected is not { IsRejected: false } selected || selected.Kind == EditKind.Chapter)
        {
            return null;
        }

        var area = AreaOf(selected, new Rect(0, MarkerHeight, ActualWidth, BarHeight));
        if (point.Y < area.Top - 3 || point.Y > area.Bottom + 3)
        {
            return null;
        }

        // Inside a short edit the reach shrinks, so its middle can still be clicked.
        var inside = Math.Min(GripReach, area.Width / 3);
        if (point.X >= area.Left - GripReach && point.X <= area.Left + inside)
        {
            return (selected, Grip.Start);
        }

        return point.X >= area.Right - inside && point.X <= area.Right + GripReach ? (selected, Grip.End) : null;
    }

    /// <summary>Takes hold of what is at this point. False when there is nothing to drag.</summary>
    internal bool BeginDrag(Point point)
    {
        if (GripAt(point) is not { } grip)
        {
            return false;
        }

        _drag = new Drag(grip.Item, grip.Grip, grip.Item.Proposal.Start, grip.Item.Proposal.End);
        return true;
    }

    internal void DragTo(double x)
    {
        if (_drag is not { } drag)
        {
            return;
        }

        var time = Time(x);
        _drag = drag.Grip switch
        {
            Grip.Start => drag with { Start = Math.Clamp(time, 0, Math.Max(0, drag.End - ReviewViewModel.ShortestEdit)) },
            Grip.End => drag with { End = Math.Clamp(time, Math.Min(drag.Start + ReviewViewModel.ShortestEdit, _duration), _duration) },
            _ => drag with { Start = time, End = time },
        };
        InvalidateVisual();
        Seek?.Invoke(this, drag.Grip == Grip.End ? _drag.End : _drag.Start); // shows the picture at the edge
    }

    internal void EndDrag()
    {
        if (_drag is not { } drag)
        {
            return;
        }

        _drag = null;
        InvalidateVisual();
        if (drag.Start != drag.Item.Proposal.Start || drag.End != drag.Item.Proposal.End)
        {
            Moved?.Invoke(this, new EditMove(drag.Item, drag.Start, drag.End));
        }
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
        CaptureMouse();
        e.Handled = true;
        var point = e.GetPosition(this);
        if (BeginDrag(point))
        {
            var item = _drag!.Item;
            if (item.Id != _selected?.Id)
            {
                Picked?.Invoke(this, item);
            }

            return;
        }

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
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var point = e.GetPosition(this);
        if (_drag is not null)
        {
            DragTo(point.X);
        }
        else if (IsMouseCaptured)
        {
            Seek?.Invoke(this, Time(point.X));
        }
        else
        {
            Cursor = GripAt(point) is null ? Cursors.Hand : Cursors.SizeWE;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        EndDrag();
        ReleaseMouseCapture();
    }

    /// <summary>Another window took the mouse away in the middle of a drag.</summary>
    protected override void OnLostMouseCapture(MouseEventArgs e) => CancelDrag();

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        InvalidateVisual();
    }

    private double X(double time) => Math.Clamp(time / _duration, 0, 1) * ActualWidth;

    private double Time(double x) => ActualWidth <= 0 ? 0 : Math.Clamp(x / ActualWidth, 0, 1) * _duration;

    private Brush Find(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;
}
