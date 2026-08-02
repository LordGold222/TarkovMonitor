using Xunit;

namespace TarkovMonitor.Tests;

public sealed class PlayerPositionStoreTests
{
    [Fact]
    public void RaidLifecyclePublishesAndClearsPosition()
    {
        var store = new PlayerPositionStore();
        var changes = 0;
        store.Changed += (_, _) => changes++;

        store.BeginRaid("customs");
        store.Update(
            new PlayerPositionEventArgs(
                new RaidInfo { Map = new TarkovDev.Map { nameId = "bigmap", normalizedName = "customs" } },
                new Profile(),
                new Position(10, 2, -20),
                42,
                "position.png"),
            "customs");

        Assert.True(store.RaidActive);
        Assert.Equal("customs", store.Current?.MapKey);
        Assert.Equal(10, store.Current?.X);

        store.EndRaid();

        Assert.False(store.RaidActive);
        Assert.Null(store.Current);
        Assert.Null(store.ActiveMapKey);
        Assert.Equal(3, changes);
    }

    [Fact]
    public void DuplicateBeginRaidKeepsTheSameSession()
    {
        var store = new PlayerPositionStore();

        store.BeginRaid("customs");
        var session = store.RaidSessionId;
        store.BeginRaid("customs");

        Assert.Equal(session, store.RaidSessionId);
        store.EndRaid();
        store.BeginRaid("customs");
        Assert.Equal(session + 1, store.RaidSessionId);
    }
}
