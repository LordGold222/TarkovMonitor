using System.Drawing;
using Xunit;

namespace TarkovMonitor.Tests;

public sealed class MapOverlayPlacementTests
{
    [Fact]
    public void DefaultPlacementUsesUpperRightMargin()
    {
        var location = MapOverlayPlacement.Default(
            new Rectangle(0, 0, 1920, 1040),
            new Size(360, 360));

        Assert.Equal(new Point(1536, 24), location);
    }

    [Fact]
    public void RestoreSupportsMonitorsWithNegativeCoordinates()
    {
        var location = MapOverlayPlacement.Restore(
            new Rectangle(-1920, -200, 1920, 1080),
            new Size(360, 360),
            125,
            80);

        Assert.Equal(new Point(-1795, -120), location);
    }

    [Fact]
    public void CapturedOffsetRestoresTheSameLocationOnNegativeCoordinateMonitor()
    {
        var workingArea = new Rectangle(-1920, -200, 1920, 1080);
        var overlaySize = new Size(420, 420);
        var original = new Point(-1640, 75);

        var offset = MapOverlayPlacement.CaptureOffset(workingArea, overlaySize, original);
        var restored = MapOverlayPlacement.Restore(
            workingArea, overlaySize, offset.X, offset.Y);

        Assert.Equal(original, restored);
    }

    [Theory]
    [InlineData(1800, 900, 1560, 680)]
    [InlineData(-100, -100, 0, 0)]
    public void RestoreClampsCompleteOverlayInsideWorkingArea(
        int offsetX,
        int offsetY,
        int expectedX,
        int expectedY)
    {
        var location = MapOverlayPlacement.Restore(
            new Rectangle(0, 0, 1920, 1040),
            new Size(360, 360),
            offsetX,
            offsetY);

        Assert.Equal(new Point(expectedX, expectedY), location);
    }
}
