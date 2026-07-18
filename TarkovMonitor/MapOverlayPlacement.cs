namespace TarkovMonitor;

internal static class MapOverlayPlacement
{
    private const int DefaultMargin = 24;

    public static Point Default(Rectangle workingArea, Size overlaySize)
    {
        return Clamp(
            workingArea,
            overlaySize,
            new Point(
                workingArea.Right - overlaySize.Width - DefaultMargin,
                workingArea.Top + DefaultMargin));
    }

    public static Point Restore(Rectangle workingArea, Size overlaySize, int offsetX, int offsetY)
    {
        return Clamp(
            workingArea,
            overlaySize,
            new Point(workingArea.Left + offsetX, workingArea.Top + offsetY));
    }

    public static Point CaptureOffset(Rectangle workingArea, Size overlaySize, Point location)
    {
        var clamped = Clamp(workingArea, overlaySize, location);
        return new Point(
            clamped.X - workingArea.Left,
            clamped.Y - workingArea.Top);
    }

    public static Point Clamp(Rectangle workingArea, Size overlaySize, Point location)
    {
        var maximumX = Math.Max(workingArea.Left, workingArea.Right - overlaySize.Width);
        var maximumY = Math.Max(workingArea.Top, workingArea.Bottom - overlaySize.Height);
        return new Point(
            Math.Clamp(location.X, workingArea.Left, maximumX),
            Math.Clamp(location.Y, workingArea.Top, maximumY));
    }
}
