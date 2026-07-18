namespace TarkovMonitor;

internal sealed record PlayerPositionSnapshot(
    long RaidSessionId,
    string MapKey,
    float X,
    float Y,
    float Z,
    float Rotation,
    string ScreenshotFilename);

internal sealed class PlayerPositionStore
{
    private readonly object sync = new();
    private PlayerPositionSnapshot? current;
    private string? activeMapKey;
    private bool raidActive;
    private long raidSessionId;

    public event EventHandler? Changed;

    public PlayerPositionSnapshot? Current
    {
        get
        {
            lock (sync)
            {
                return current;
            }
        }
    }

    public string? ActiveMapKey
    {
        get
        {
            lock (sync)
            {
                return activeMapKey;
            }
        }
    }

    public bool RaidActive
    {
        get
        {
            lock (sync)
            {
                return raidActive;
            }
        }
    }

    public long RaidSessionId
    {
        get { lock (sync) return raidSessionId; }
    }

    public void BeginRaid(string? mapKey)
    {
        lock (sync)
        {
            if (!raidActive || (!string.IsNullOrEmpty(mapKey) &&
                !string.Equals(activeMapKey, mapKey, StringComparison.OrdinalIgnoreCase)))
            {
                raidSessionId++;
            }
            raidActive = true;
            activeMapKey = mapKey;
            current = null;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateMap(string? mapKey)
    {
        lock (sync)
        {
            activeMapKey = mapKey;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Update(PlayerPositionEventArgs position, string mapKey)
    {
        lock (sync)
        {
            raidActive = true;
            activeMapKey = mapKey;
            current = new PlayerPositionSnapshot(
                raidSessionId,
                mapKey,
                position.Position.X,
                position.Position.Y,
                position.Position.Z,
                position.Rotation,
                position.Filename);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void EndRaid()
    {
        lock (sync)
        {
            raidActive = false;
            activeMapKey = null;
            current = null;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
