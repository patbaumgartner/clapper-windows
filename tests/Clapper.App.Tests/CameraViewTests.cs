using System.Windows;
using PatBaumgartner.Clapper.App.Controls;
using PatBaumgartner.Clapper.Core.Editing;
using Xunit;

namespace PatBaumgartner.Clapper.App.Tests;

/// <summary>Drags a camera of 200 that stands in the middle of a 1000 by 600 picture.</summary>
public sealed class CameraViewTests
{
    private static readonly CameraCircle Middle = new(500, 300, 200);

    private static CameraCircle? Drag(Point from, Point to, bool cancel = false)
    {
        CameraCircle? placed = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var view = new CameraView();
                view.Measure(new Size(1000, 600));
                view.Arrange(new Rect(0, 0, 1000, 600));
                view.Show(Middle, 0);
                view.Placed += (_, circle) => placed = circle;
                view.BeginDrag(from);
                view.DragTo(to);
                if (cancel)
                {
                    view.CancelDrag();
                }

                view.EndDrag();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA); // WPF controls need it
        thread.Start();
        thread.Join();
        Assert.Null(failure);
        return placed;
    }

    [Theory]
    [InlineData(300, 250, 300, 250)]
    [InlineData(-500, 5000, 100, 500)] // cannot leave the picture
    public void Dragging_moves_it_and_keeps_its_size(double x, double y, double centerX, double centerY) =>
        Assert.Equal(new CameraCircle(centerX, centerY, 200), Drag(new Point(500, 300), new Point(x, y)));

    [Fact]
    public void The_dot_on_the_edge_resizes_it_around_its_middle()
    {
        var edge = 500 + 100 * Math.Sqrt(0.5);

        Assert.Equal(new CameraCircle(500, 300, 400), Drag(new Point(edge, edge - 200), new Point(700, 300)));
        Assert.Equal(600 * CameraTrack.SmallestSize, Drag(new Point(edge, edge - 200), new Point(501, 300))!.Value.Size, 0.001);
    }

    [Fact]
    public void A_click_or_a_canceled_drag_changes_nothing()
    {
        Assert.Null(Drag(new Point(500, 300), new Point(501, 301)));
        Assert.Null(Drag(new Point(500, 300), new Point(200, 200), cancel: true));
    }
}
