using Xunit;

namespace TarkovMonitor.Tests;

public sealed class MapOverlayCatalogTests
{
    [Fact]
    public void CatalogContainsEveryCurrentPlayableMap()
    {
        Assert.Equal(13, MapOverlayCatalog.All.Count);
        Assert.All(MapOverlayCatalog.All, definition =>
        {
            Assert.False(string.IsNullOrWhiteSpace(definition.Key));
            Assert.StartsWith("https://", definition.AssetUrl);
            Assert.Equal(2, definition.Bounds.Length);
        });
    }

    [Theory]
    [InlineData("night-factory", "factory")]
    [InlineData("ground-zero-21", "ground-zero")]
    [InlineData("the-lab-dark", "the-lab")]
    public void VariantAliasesResolveToParentGeometry(string alias, string expectedKey)
    {
        Assert.Equal(expectedKey, MapOverlayCatalog.Find(alias)?.Key);
    }

    [Fact]
    public void CalibratedMapCentersNormalizeToOverlayCenter()
    {
        foreach (var definition in MapOverlayCatalog.All.Where(map => map.PositionCalibrated))
        {
            var centerX = (definition.Bounds[0][0] + definition.Bounds[1][0]) / 2;
            var centerZ = (definition.Bounds[0][1] + definition.Bounds[1][1]) / 2;
            var normalized = MapOverlayProjection.Normalize(definition, centerX, centerZ);
            Assert.InRange(normalized.Left, .499999, .500001);
            Assert.InRange(normalized.Top, .499999, .500001);
        }
    }

    [Fact]
    public void RotationMatchesTarkovDevQuarterTurnAdjustment()
    {
        var factory = Assert.IsType<MapOverlayDefinition>(MapOverlayCatalog.Find("factory"));
        var customs = Assert.IsType<MapOverlayDefinition>(MapOverlayCatalog.Find("customs"));
        Assert.Equal(315, MapOverlayProjection.MarkerRotation(factory, 45));
        Assert.Equal(225, MapOverlayProjection.MarkerRotation(customs, 45));
    }
}
