using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;
using Xunit;

namespace PatBaumgartner.Clapper.Core.Tests;

public sealed class CameraTrackTests
{
    private static readonly (double, double) Hd = (1280, 720);
    private static readonly CameraCircle Home = CameraTrack.Corner(right: true, bottom: true, 1280, 720);
    private static readonly EditRegion Left = CameraMoves.Region(0.2, 0.5, 0.5, 1280, 720);

    private static EditProposal Camera(double start, double end, CameraLook look = CameraLook.Bubble, EditRegion? region = null, string id = "") =>
        EditChange.ByUser("take-1", EditKind.Camera, start, end) with { Id = id.Length > 0 ? id : $"c{start}", Camera = look, Region = region };

    private static CameraTrack Compile(double duration, params EditProposal[] edits) =>
        CameraTrack.Compile(edits, TimelineCompiler.Compile("take-1", duration, edits), Home, Hd, Hd);

    [Fact]
    public void Without_edits_the_camera_stays_in_its_corner()
    {
        var track = Compile(10);

        Assert.Single(track.Stops);
        Assert.Equal(Home, track.CircleAt(7));
        Assert.Equal(0, track.FullAt(7));
    }

    [Fact]
    public void It_glides_to_a_new_place_and_back()
    {
        var track = Compile(10, Camera(3, 6, region: Left));

        Assert.Equal(Home, track.CircleAt(2.9));
        Assert.InRange(track.CircleAt(3.3).CenterX, 257, Home.CenterX - 1);
        var there = track.CircleAt(4);
        Assert.Equal(256, there.CenterX, 0.01);
        Assert.Equal(360, there.CenterY, 0.01);
        Assert.Equal(360, there.Size, 0.01);
        Assert.Equal(Home, track.CircleAt(6.7));
        Assert.Equal(there, track.CircleAt(3, settled: true)); // what someone sees who just put it there
    }

    [Fact]
    public void Moves_follow_the_cuts_and_one_inside_a_cut_is_gone()
    {
        var cut = EditChange.ByUser("take-1", EditKind.Cut, 1, 5);
        var track = Compile(10, cut, Camera(2, 4, region: Left), Camera(7, 8, CameraLook.Hidden));

        Assert.Equal([0, 3, 4, 4], track.Stops.Select(s => s.Start).ToArray());
        Assert.Equal(0, track.CircleAt(3.9).Size);
    }

    [Fact]
    public void Hidden_shrinks_where_it_is_and_grows_where_it_appears()
    {
        var track = Compile(10, Camera(2, 4, CameraLook.Hidden), Camera(4, 10, region: Left));

        Assert.Equal(Home.CenterX, track.CircleAt(2.3).CenterX);
        Assert.InRange(track.CircleAt(2.3).Size, 1, Home.Size - 1);
        Assert.Equal(0, track.CircleAt(3).Size);
        Assert.Equal(256, track.CircleAt(4.2).CenterX, 0.01);
        Assert.InRange(track.CircleAt(4.2).Size, 1, 359);
    }

    [Fact]
    public void A_full_camera_fades_but_not_at_the_ends_of_the_video()
    {
        var track = Compile(10, Camera(0, 2, CameraLook.Full), Camera(5, 7, CameraLook.Full), Camera(7, 10, region: Left));

        Assert.Equal(1, track.FullAt(0));
        Assert.Equal(0.5, track.FullAt(1.85), 0.01);
        Assert.Equal(0.5, track.FullAt(5.15), 0.01);
        Assert.Equal(0, track.FullAt(7));
        Assert.Equal(256, track.CircleAt(6.8).CenterX, 0.01); // already there when the full camera fades out
    }

    [Fact]
    public void A_place_near_an_edge_is_near_that_edge_in_an_upright_video()
    {
        var corner = CameraMoves.Region(1, 1, 0.25, 1920, 1080);

        var circle = CameraTrack.Fit(corner, 1920, 1080, 1080, 1920);

        Assert.Equal(270, circle.Size, 0.01);
        Assert.Equal(1080 - 135, circle.CenterX, 0.01);
        Assert.Equal(1920 - 135, circle.CenterY, 0.01);
    }

    [Fact]
    public void Placing_holds_until_the_next_placement()
    {
        EditProposal[] edits = [Camera(6, 8, CameraLook.Full)];

        var added = Assert.Single(CameraMoves.Place(edits, "take-1", 10, 2, CameraLook.Bubble, Left).Saved);

        Assert.Equal((2, 6), (added.Start, added.End));
        Assert.Equal(EditStatus.Accepted, added.Status);
    }

    [Fact]
    public void Placing_again_later_is_a_move_and_right_away_a_correction()
    {
        EditProposal[] edits = [Camera(2, 10, region: Left, id: "a")];
        var right = CameraMoves.Region(0.8, 0.5, 0.3, 1280, 720);

        var move = CameraMoves.Place(edits, "take-1", 10, 5, CameraLook.Bubble, right);
        Assert.Equal([("a", 2, 5), (move.Saved[1].Id, 5, 10)], move.Saved.Select(e => (e.Id, e.Start, e.End)));
        Assert.Equal(Left, move.Saved[0].Region);

        var correction = Assert.Single(CameraMoves.Place(edits, "take-1", 10, 2.5, CameraLook.Bubble, right).Saved);
        Assert.Equal(("a", 2.0, 10.0), (correction.Id, correction.Start, correction.End));
        Assert.Equal(right, correction.Region);
    }
}
