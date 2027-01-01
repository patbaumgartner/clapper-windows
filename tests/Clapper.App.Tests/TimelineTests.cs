using System.Windows;
using PatBaumgartner.Clapper.App.Controls;
using PatBaumgartner.Clapper.App.ViewModels;
using PatBaumgartner.Clapper.Core.Domain;
using Xunit;

namespace PatBaumgartner.Clapper.App.Tests;

/// <summary>Drags on a timeline that is 1000 wide and 10 seconds long, so 100 is one second.</summary>
public sealed class TimelineTests
{
    private const double Bar = 28;
    private const double Dots = 5;

    private static ProposalItem Item(EditKind kind, double start, double end) =>
        new(new EditProposal { Id = kind.ToString(), Kind = kind, Start = start, End = end }, _ => { });

    private static EditMove? DragOn(ProposalItem item, ProposalItem? selected, Point from, double to, bool cancel = false)
    {
        EditMove? move = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var timeline = new Timeline();
                timeline.Measure(new Size(1000, 100));
                timeline.Arrange(new Rect(0, 0, 1000, timeline.Height));
                timeline.Show([item], selected, 10, null);
                timeline.Moved += (_, m) => move = m;
                if (timeline.BeginDrag(from))
                {
                    timeline.DragTo(to);
                    if (cancel)
                    {
                        timeline.CancelDrag();
                    }

                    timeline.EndDrag();
                }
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
        return move;
    }

    [Theory]
    [InlineData(200, 150, 1.5, 4)] // the left edge
    [InlineData(400, 650, 2, 6.5)] // the right edge
    [InlineData(200, 900, 3.9, 4)] // cannot pass the other edge
    [InlineData(400, 5000, 2, 10)] // cannot leave the take
    public void Dragging_an_edge_moves_only_that_edge(double from, double to, double start, double end)
    {
        var item = Item(EditKind.Cut, 2, 4);
        var move = DragOn(item, item, new Point(from, Bar), to);

        Assert.NotNull(move);
        Assert.Equal(start, move.Start, 0.001);
        Assert.Equal(end, move.End, 0.001);
    }

    [Fact]
    public void Only_the_selected_edit_has_edges_to_drag()
    {
        var item = Item(EditKind.Cut, 2, 4);
        Assert.Null(DragOn(item, null, new Point(200, Bar), 100));
        Assert.Null(DragOn(item, item, new Point(300, Bar), 100)); // the middle moves the playhead
    }

    [Fact]
    public void A_chapter_can_be_dragged_without_selecting_it_first()
    {
        var move = DragOn(Item(EditKind.Chapter, 2, 2), null, new Point(203, Dots), 700);
        Assert.Equal((7, 7), (move!.Start, move.End));
    }

    [Fact]
    public void A_canceled_drag_changes_nothing()
    {
        var item = Item(EditKind.Cut, 2, 4);
        Assert.Null(DragOn(item, item, new Point(200, Bar), 100, cancel: true));
    }
}
