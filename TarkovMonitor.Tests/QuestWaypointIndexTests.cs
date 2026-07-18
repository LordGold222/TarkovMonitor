using Xunit;

namespace TarkovMonitor.Tests;

public sealed class QuestWaypointIndexTests
{
    [Fact]
    public void IndexesByMapFiltersActiveTasksAndDeduplicatesZones()
    {
        var duplicate = new TarkovDev.TaskObjectiveZone
        {
            id = "zone",
            mapId = "map-a",
            position = new Position(10, 20, 30),
        };
        QuestWaypointIndex.Rebuild(new[]
        {
            new TarkovDev.Task
            {
                id = "active",
                name = "Active task",
                objectives =
                {
                    new TarkovDev.TaskObjective
                    {
                        id = "objective",
                        description = "Visit the location",
                        zones = { duplicate, duplicate },
                    },
                },
            },
            new TarkovDev.Task
            {
                id = "inactive",
                name = "Inactive task",
                objectives =
                {
                    new TarkovDev.TaskObjective
                    {
                        id = "other",
                        zones =
                        {
                            new TarkovDev.TaskObjectiveZone
                            {
                                id = "other-zone",
                                mapId = "map-a",
                                position = new Position(1, 2, 3),
                            },
                        },
                    },
                },
            },
        });

        var result = QuestWaypointIndex.Get(
            "map-a",
            new HashSet<string>(StringComparer.Ordinal) { "active" });

        var waypoint = Assert.Single(result);
        Assert.Equal("active", waypoint.TaskId);
        Assert.Equal("Visit the location", waypoint.ObjectiveDescription);
        Assert.Equal(10, waypoint.Position.X);
    }

    [Fact]
    public void ReturnsNoWaypointsForOtherMapsOrNoActiveTasks()
    {
        QuestWaypointIndex.Rebuild(Array.Empty<TarkovDev.Task>());
        Assert.Empty(QuestWaypointIndex.Get("missing", new HashSet<string>()));
    }
}
