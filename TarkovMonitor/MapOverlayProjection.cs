namespace TarkovMonitor;

internal static class MapOverlayProjection
{
    public static (double Left, double Top) Normalize(MapOverlayDefinition definition, double x, double z)
    {
        var point = Project(definition, x, z);
        var first = definition.Bounds[0];
        var second = definition.Bounds[1];
        var corners = new[]
        {
            Project(definition, first[0], first[1]),
            Project(definition, first[0], second[1]),
            Project(definition, second[0], first[1]),
            Project(definition, second[0], second[1]),
        };
        var minX = corners.Min(corner => corner.X);
        var maxX = corners.Max(corner => corner.X);
        var minY = corners.Min(corner => corner.Y);
        var maxY = corners.Max(corner => corner.Y);
        return ((point.X - minX) / (maxX - minX), (point.Y - minY) / (maxY - minY));
    }

    public static double MarkerRotation(MapOverlayDefinition definition, double playerRotation)
    {
        var mapAdjustment = definition.CoordinateRotation is 90 or 270 ? 180 : 0;
        return playerRotation + definition.CoordinateRotation + mapAdjustment;
    }

    private static (double X, double Y) Project(MapOverlayDefinition definition, double x, double z)
    {
        var radians = definition.CoordinateRotation * Math.PI / 180;
        var rotatedX = x * Math.Cos(radians) - z * Math.Sin(radians);
        var rotatedZ = x * Math.Sin(radians) + z * Math.Cos(radians);
        return (
            rotatedX * definition.ScaleX + definition.MarginX,
            rotatedZ * definition.ScaleY * -1 + definition.MarginY);
    }
}
