namespace TarkovMonitor;

internal sealed record PlayerPositionSnapshot(
    string MapKey,
    float X,
    float Y,
    float Z,
    float Rotation,
    string ScreenshotFilename,
    DateTimeOffset CapturedAt);

internal sealed class PlayerPositionStore
{
    private readonly object sync = new();
    private PlayerPositionSnapshot? current;
    private string? activeMapKey;
    private bool raidActive;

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

    public void BeginRaid(string? mapKey)
    {
        lock (sync)
        {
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
                mapKey,
                position.Position.X,
                position.Position.Y,
                position.Position.Z,
                position.Rotation,
                position.Filename,
                DateTimeOffset.Now);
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
