namespace TarkovMonitor;

internal sealed record MapNavigationMarker(double X, double Y, double Z, string Icon, string? Label, string Kind);

internal static class MapNavigationMarkers
{
    public static IReadOnlyList<MapNavigationMarker> Get(MapOverlayDefinition definition, MapOverlayLayerDefinition? activeLayer)
    {
        var map = TarkovDev.Maps.FirstOrDefault(candidate =>
            candidate.normalizedName.Equals(definition.Key, StringComparison.OrdinalIgnoreCase) ||
            candidate.nameId.Equals(definition.Key, StringComparison.OrdinalIgnoreCase));
        if (map is null) return Array.Empty<MapNavigationMarker>();

        var markers = new List<MapNavigationMarker>();
        foreach (var extract in map.extracts ?? new())
        {
            var faction = string.IsNullOrWhiteSpace(extract.faction) ? "shared" : extract.faction.ToLowerInvariant();
            var enabled = faction switch
            {
                "pmc" => Properties.Settings.Default.mapOverlayShowPmcExtracts,
                "scav" => Properties.Settings.Default.mapOverlayShowScavExtracts,
                _ => Properties.Settings.Default.mapOverlayShowSharedExtracts,
            };
            if (enabled && IsOnLayer(definition, activeLayer, extract.position))
                markers.Add(ToMarker(extract, faction == "pmc" ? "◆" : faction == "scav" ? "●" : "◇",
                    Properties.Settings.Default.mapOverlayShowMarkerNames ? extract.name : null, $"extract-{faction}"));
        }
        if (Properties.Settings.Default.mapOverlayShowTransits)
            markers.AddRange((map.transits ?? new()).Where(item => IsOnLayer(definition, activeLayer, item.position))
                .Select(item => ToMarker(item, "⇄", Properties.Settings.Default.mapOverlayShowMarkerNames
                    ? (string.IsNullOrWhiteSpace(item.description) ? item.name : item.description) : null, "transit")));
        if (Properties.Settings.Default.mapOverlayShowHazards)
            markers.AddRange((map.hazards ?? new()).Where(item => IsOnLayer(definition, activeLayer, item.position))
                .Select(item => ToMarker(item, "⚠", null, "hazard")));
        if (Properties.Settings.Default.mapOverlayShowBtrStops)
            markers.AddRange((map.btrStops ?? new()).Where(item => IsOnLayer(definition, activeLayer,
                    new Position(item.x, item.y, item.z)))
                .Select(item => new MapNavigationMarker(item.x, item.y, item.z, "▣",
                    Properties.Settings.Default.mapOverlayShowMarkerNames ? item.name : null, "btr")));
        if (Properties.Settings.Default.mapOverlayShowQuests &&
            TarkovTracker.ValidToken &&
            TarkovTracker.CurrentProfileId == GameWatcher.CurrentProfile.Id)
        {
            var activeTaskIds = TarkovTracker.Progress.data.tasksProgress
                .Where(task => !task.complete && !task.failed && !task.invalid)
                .Select(task => task.id)
                .ToHashSet(StringComparer.Ordinal);
            markers.AddRange(QuestWaypointIndex.Get(map.id, activeTaskIds)
                .Where(waypoint => IsOnLayer(definition, activeLayer, waypoint.Position))
                .Select(waypoint => new MapNavigationMarker(
                    waypoint.Position.X,
                    waypoint.Position.Y,
                    waypoint.Position.Z,
                    "!",
                    Properties.Settings.Default.mapOverlayShowMarkerNames
                        ? $"{waypoint.TaskName} — {waypoint.ObjectiveDescription}"
                        : null,
                    "quest")));
        }
        return markers;
    }

    private static bool IsOnLayer(MapOverlayDefinition definition, MapOverlayLayerDefinition? active, Position position) =>
        MapOverlayLayerSelector.Select(definition, position.X, position.Y, position.Z)?.Name == active?.Name;

    private static MapNavigationMarker ToMarker(TarkovDev.MapMarker marker, string icon, string? label, string kind) =>
        new(marker.position.X, marker.position.Y, marker.position.Z, icon, label, kind);
}
