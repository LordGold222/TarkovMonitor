using Xunit;

namespace TarkovMonitor.Tests;

public sealed class MapOverlayLayerSelectorTests
{
    [Theory]
    [InlineData(-1.01, "Tunnels")]
    [InlineData(-1, null)]
    [InlineData(3, "2nd Floor")]
    [InlineData(6, "3rd Floor")]
    public void FactoryUsesHalfOpenHeightRanges(double height, string? expected)
    {
        var map = Assert.IsType<MapOverlayDefinition>(MapOverlayCatalog.Find("factory"));
        Assert.Equal(expected, MapOverlayLayerSelector.Select(map, 0, height, 0)?.Name);
    }

    [Fact]
    public void BoundedFloorFallsBackOutsideBuilding()
    {
        var map = Assert.IsType<MapOverlayDefinition>(MapOverlayCatalog.Find("interchange"));
        Assert.Equal("2nd Floor", MapOverlayLayerSelector.Select(map, 0, 30, 0)?.Name);
        Assert.Null(MapOverlayLayerSelector.Select(map, 500, 30, 400));
    }
}
