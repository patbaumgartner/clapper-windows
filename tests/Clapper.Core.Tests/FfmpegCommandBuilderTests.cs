using Clapper.Core.Domain;
using Clapper.Core.Editing;
using Clapper.Core.Export;
using Xunit;

namespace Clapper.Core.Tests;

public class FfmpegCommandBuilderTests
{
    private static string Filter(IReadOnlyList<string> args) =>
        args[((IList<string>)args).IndexOf("-filter_complex") + 1];
    [Fact]
    public void Probe_arguments_ask_for_streams_and_format()
    {
        var args = FfmpegCommandBuilder.BuildProbeArguments("video.mp4");

        Assert.Contains("-show_streams", args);
        Assert.Contains("-show_format", args);
        Assert.Contains("video.mp4", args);
    }

    [Fact]
    public void Export_builds_trim_retime_and_concat_per_segment()
    {
        var segments = new[]
        {
            new RenderSegment("take-1", 0, 10, 1.0, null, null),
            new RenderSegment("take-1", 12, 32, 4.0, null, null),
        };

        var args = FfmpegCommandBuilder.BuildExportArguments(
            "in.mp4", segments, ExportProfile.YouTube, "out.mp4", 1920, 1080, hasAudio: true);

        var filter = Filter(args);

        Assert.Contains("trim=start=0:end=10", filter);
        Assert.Contains("trim=start=12:end=32", filter);
        Assert.Contains("setpts=(PTS-STARTPTS)", filter);
        Assert.Contains("/4", filter);                    // 4x speed on the second segment
        Assert.Contains("atrim=start=12:end=32", filter);
        Assert.Contains("atempo=4", filter);
        // concat consumes interleaved inputs: video then audio per segment.
        Assert.Contains("[v0][a0][v1][a1]concat=n=2:v=1:a=1[vout][aout]", filter);
        Assert.Contains("-movflags", args);
        Assert.Equal("out.mp4", args[^1]);
    }

    [Fact]
    public void Normal_speed_segments_have_no_retime()
    {
        var segments = new[] { new RenderSegment("take-1", 0, 10, 1.0, null, null) };

        var args = FfmpegCommandBuilder.BuildExportArguments(
            "in.mp4", segments, ExportProfile.YouTube, "out.mp4", 1920, 1080, hasAudio: true);

        var filter = Filter(args);
        Assert.DoesNotContain("setpts=(PTS-STARTPTS)/", filter);
        Assert.DoesNotContain("atempo", filter);
    }

    [Fact]
    public void Zoom_becomes_a_crop_in_even_pixels()
    {
        var region = new EditRegion(0.25, 0.5, 0.5, 0.5); // half of a 1920x1080 frame, lower middle
        var segments = new[] { new RenderSegment("take-1", 0, 10, 1.0, region, null) };

        var args = FfmpegCommandBuilder.BuildExportArguments(
            "in.mp4", segments, ExportProfile.YouTube, "out.mp4", 1920, 1080, hasAudio: false);

        var filter = Filter(args);
        Assert.Contains("crop=960:540:480:540", filter); // even pixels, inside the frame
        Assert.DoesNotContain("atrim", filter);           // no audio stream
        Assert.Contains("concat=n=1:v=1:a=0[vout]", filter);
        Assert.Equal(1, args.Count(a => a == "-map"));   // video only
    }

    [Fact]
    public void Blur_splits_blurs_and_overlays()
    {
        var region = new EditRegion(0.0, 0.0, 0.2, 0.1);
        var segments = new[] { new RenderSegment("take-1", 0, 10, 1.0, null, region) };

        var args = FfmpegCommandBuilder.BuildExportArguments(
            "in.mp4", segments, ExportProfile.YouTube, "out.mp4", 1920, 1080, hasAudio: true);

        var filter = Filter(args);
        Assert.Contains("split[base0][fg0]", filter);
        Assert.Contains("boxblur=luma_radius=20", filter);
        Assert.Contains("overlay=0:0", filter);
    }

    [Fact]
    public void Profile_controls_the_target_scale_and_pad()
    {
        var segments = new[] { new RenderSegment("take-1", 0, 10, 1.0, null, null) };

        var args = FfmpegCommandBuilder.BuildExportArguments(
            "in.mp4", segments, ExportProfile.Shorts, "out.mp4", 1920, 1080, hasAudio: true);

        var filter = Filter(args);
        Assert.Contains("scale=1080:1920", filter);
        Assert.Contains("pad=1080:1920", filter);
    }

    [Fact]
    public void Empty_segment_list_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => FfmpegCommandBuilder.BuildExportArguments(
            "in.mp4", [], ExportProfile.YouTube, "out.mp4", 1920, 1080, true));
    }

    [Theory]
    [InlineData(0.0, 0.0, 1.0, 1.0, 1920, 1080, 0, 0, 1920, 1080)]
    [InlineData(0.5, 0.5, 0.25, 0.25, 1920, 1080, 960, 540, 480, 270)]
    [InlineData(0.5, 0.5, 0.75, 0.75, 1920, 1080, 960, 540, 960, 540)] // grows past the edge: kept inside
    public void PixelRegion_clamps_and_rounds(double x, double y, double w, double h, int sw, int sh, int ex, int ey, int ew, int eh)
    {
        var (px, py, pw, ph) = FfmpegCommandBuilder.PixelRegion(new EditRegion(x, y, w, h), sw, sh);
        Assert.Equal(ex, px);
        Assert.Equal(ey, py);
        Assert.Equal(ew, pw);
        Assert.Equal(eh, ph);
        Assert.Equal(0, pw % 2);
        Assert.Equal(0, ph % 2);
    }

    [Fact]
    public void Unknown_export_profile_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => ExportProfile.FromId("vhs"));
    }

    [Fact]
    public void Known_profiles_resolve()
    {
        Assert.Equal(ExportProfile.YouTube, ExportProfile.FromId("youtube"));
        Assert.Equal(ExportProfile.Shorts, ExportProfile.FromId("SHORTS"));
    }
}