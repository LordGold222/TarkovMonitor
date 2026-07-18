namespace TarkovMonitor;

internal sealed record QuestWaypoint(
    string TaskId,
    string TaskName,
    string ObjectiveId,
    string ObjectiveDescription,
    string ZoneId,
    Position Position);

internal static class QuestWaypointIndex
{
    private static IReadOnlyDictionary<string, IReadOnlyList<QuestWaypoint>> byMapId =
        new Dictionary<string, IReadOnlyList<QuestWaypoint>>(StringComparer.OrdinalIgnoreCase);

    internal static void Rebuild(IEnumerable<TarkovDev.Task> tasks)
    {
        var next = new Dictionary<string, List<QuestWaypoint>>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<(string Task, string Objective, string Zone, string Map, float X, float Y, float Z)>();
        foreach (var task in tasks)
        {
            foreach (var objective in task.objectives)
            {
                foreach (var zone in objective.zones)
                {
                    var identity = (
                        task.id,
                        objective.id,
                        zone.id,
                        zone.mapId,
                        zone.position.X,
                        zone.position.Y,
                        zone.position.Z);
                    if (!seen.Add(identity)) continue;

                    if (!next.TryGetValue(zone.mapId, out var waypoints))
                    {
                        waypoints = new List<QuestWaypoint>();
                        next[zone.mapId] = waypoints;
                    }
                    waypoints.Add(new QuestWaypoint(
                        task.id,
                        task.name,
                        objective.id,
                        objective.description,
                        zone.id,
                        zone.position));
                }
            }
        }

        byMapId = next.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<QuestWaypoint>)pair.Value,
            StringComparer.OrdinalIgnoreCase);
    }

    internal static IReadOnlyList<QuestWaypoint> Get(
        string mapId,
        IReadOnlySet<string> activeTaskIds)
    {
        if (!byMapId.TryGetValue(mapId, out var waypoints) || activeTaskIds.Count == 0)
            return Array.Empty<QuestWaypoint>();
        return waypoints.Where(waypoint => activeTaskIds.Contains(waypoint.TaskId)).ToArray();
    }
}
