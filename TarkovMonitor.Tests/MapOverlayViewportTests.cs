using Xunit;

namespace TarkovMonitor.Tests;

public sealed class MapOverlayViewportTests
{
    [Fact]
    public void OneToOneZoomAlwaysShowsTheWholeMap()
    {
        var viewport = MapOverlayViewport.Calculate(1, .9, .1);
        Assert.Equal(new MapOverlayViewport(1, 0, 0), viewport);
    }

    [Fact]
    public void ZoomCentersOnPlayerAwayFromEdges()
    {
        var viewport = MapOverlayViewport.Calculate(2, .5, .25);
        Assert.Equal(2, viewport.Scale);
        Assert.Equal(-.5, viewport.Left, 6);
        Assert.Equal(0, viewport.Top, 6);
    }

    [Fact]
    public void ZoomClampsAtMapEdges()
    {
        var topLeft = MapOverlayViewport.Calculate(3, 0, 0);
        var bottomRight = MapOverlayViewport.Calculate(3, 1, 1);
        Assert.Equal(0, topLeft.Left);
        Assert.Equal(0, topLeft.Top);
        Assert.Equal(-2, bottomRight.Left);
        Assert.Equal(-2, bottomRight.Top);
    }

    [Fact]
    public void MissingPlayerCentersTheMap()
    {
        var viewport = MapOverlayViewport.Calculate(3, null, null);
        Assert.Equal(-1, viewport.Left);
        Assert.Equal(-1, viewport.Top);
    }
}
