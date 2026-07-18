namespace TarkovMonitor;

internal sealed class MapOverlayViewState
{
    private static readonly double[] ZoomLevels = { 1d, 1.5d, 2d, 3d };
    private int zoomIndex;
    private bool largeMap;

    public MapOverlayViewState()
    {
        zoomIndex = Math.Clamp(Properties.Settings.Default.mapOverlayZoomIndex, 0, ZoomLevels.Length - 1);
    }

    internal event EventHandler? Changed;
    internal event EventHandler? LargeMapChanged;

    internal double Zoom => largeMap ? 1d : ZoomLevels[zoomIndex];
    internal int ZoomIndex => zoomIndex;
    internal bool LargeMap => largeMap;

    internal void CycleZoom()
    {
        if (largeMap) return;
        zoomIndex = (zoomIndex + 1) % ZoomLevels.Length;
        Properties.Settings.Default.mapOverlayZoomIndex = zoomIndex;
        Properties.Settings.Default.Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal void SetLargeMap(bool value)
    {
        if (largeMap == value) return;
        largeMap = value;
        LargeMapChanged?.Invoke(this, EventArgs.Empty);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

internal readonly record struct MapOverlayViewport(double Scale, double Left, double Top)
{
    internal static MapOverlayViewport Calculate(double scale, double? playerLeft, double? playerTop)
    {
        scale = Math.Clamp(scale, 1d, 3d);
        var left = playerLeft.HasValue
            ? .5d - Math.Clamp(playerLeft.Value, 0d, 1d) * scale
            : (1d - scale) / 2d;
        var top = playerTop.HasValue
            ? .5d - Math.Clamp(playerTop.Value, 0d, 1d) * scale
            : (1d - scale) / 2d;
        return new MapOverlayViewport(
            scale,
            Math.Clamp(left, 1d - scale, 0d),
            Math.Clamp(top, 1d - scale, 0d));
    }
}
