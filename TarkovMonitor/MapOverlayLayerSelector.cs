namespace TarkovMonitor;

internal static class MapOverlayLayerSelector
{
    public static MapOverlayLayerDefinition? Select(MapOverlayDefinition map, double x, double y, double z)
    {
        foreach (var layer in map.Layers ?? Array.Empty<MapOverlayLayerDefinition>())
        {
            foreach (var extent in layer.Extents)
            {
                if (y < extent.MinimumHeight || y >= extent.MaximumHeight)
                {
                    continue;
                }
                if (extent.Bounds is null || extent.Bounds.Any(bounds => Contains(bounds, x, z)))
                {
                    return layer;
                }
            }
        }
        return null;
    }

    private static bool Contains(double[][] bounds, double x, double z)
    {
        var minX = Math.Min(bounds[0][0], bounds[1][0]);
        var maxX = Math.Max(bounds[0][0], bounds[1][0]);
        var minZ = Math.Min(bounds[0][1], bounds[1][1]);
        var maxZ = Math.Max(bounds[0][1], bounds[1][1]);
        return x >= minX && x <= maxX && z >= minZ && z <= maxZ;
    }
}
