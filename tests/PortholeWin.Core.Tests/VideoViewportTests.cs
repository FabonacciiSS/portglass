using PortholeWin.Core;
using Xunit;

namespace PortholeWin.Core.Tests;

public class VideoViewportTests
{
    [Fact]
    public void Wider_control_letterboxes_on_the_sides()
    {
        // 400x800 control, 652x1440 video: height is the limiting dimension.
        var viewport = VideoViewport.Create(400, 800, 652, 1440);

        Assert.Equal(800.0 / 1440.0, viewport.Scale, 6);
        Assert.Equal(0, viewport.OffsetY, 6);
        Assert.True(viewport.OffsetX > 0);
    }

    [Fact]
    public void Tighter_width_letterboxes_top_and_bottom()
    {
        // 500/1200 = 0.417 is narrower than 652/1440 = 0.453, so width limits the scale.
        var viewport = VideoViewport.Create(500, 1200, 652, 1440);

        Assert.Equal(500.0 / 652.0, viewport.Scale, 6);
        Assert.Equal(0, viewport.OffsetX, 6);
        Assert.True(viewport.OffsetY > 0);
    }

    [Fact]
    public void Center_of_the_control_maps_to_center_of_the_video()
    {
        var viewport = VideoViewport.Create(400, 800, 652, 1440);

        Assert.True(viewport.TryMap(200, 400, out int x, out int y));
        Assert.Equal(326, x);
        Assert.Equal(720, y);
    }

    [Fact]
    public void Absolute_corners_map_to_video_corners()
    {
        var viewport = VideoViewport.Create(400, 800, 652, 1440);

        Assert.True(viewport.TryMap(viewport.OffsetX, 0, out int left, out int top));
        Assert.Equal(0, left);
        Assert.Equal(0, top);

        Assert.True(viewport.TryMap(
            viewport.OffsetX + 652 * viewport.Scale - 0.001,
            1440 * viewport.Scale - 0.001,
            out int right, out int bottom));

        Assert.Equal(651, right);
        Assert.Equal(1439, bottom);
    }

    [Fact]
    public void Clicks_on_the_letterbox_bar_are_rejected_not_clamped()
    {
        var viewport = VideoViewport.Create(400, 800, 652, 1440);

        // 10 px into the left bar
        Assert.False(viewport.TryMap(viewport.OffsetX - 10, 400, out _, out _));
        Assert.False(viewport.TryMap(-5, 400, out _, out _));
        Assert.False(viewport.TryMap(200, -5, out _, out _));
        Assert.False(viewport.TryMap(200, 900, out _, out _));
    }

    [Fact]
    public void Degenerate_sizes_do_not_divide_by_zero()
    {
        var viewport = VideoViewport.Create(0, 800, 652, 1440);
        Assert.False(viewport.IsValid);
        Assert.False(viewport.TryMap(10, 10, out _, out _));

        var noVideo = VideoViewport.Create(400, 800, 0, 0);
        Assert.False(noVideo.IsValid);
    }

    [Fact]
    public void Exact_aspect_match_has_no_bars()
    {
        var viewport = VideoViewport.Create(652, 1440, 652, 1440);

        Assert.Equal(1.0, viewport.Scale, 6);
        Assert.Equal(0, viewport.OffsetX, 6);
        Assert.Equal(0, viewport.OffsetY, 6);
        Assert.True(viewport.TryMap(651, 1439, out int x, out int y));
        Assert.Equal(651, x);
        Assert.Equal(1439, y);
    }
}
