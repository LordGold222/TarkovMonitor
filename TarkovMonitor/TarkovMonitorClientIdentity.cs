namespace TarkovMonitor;

internal static class TarkovMonitorClientIdentity
{
    internal const string ProjectUrl = "https://github.com/the-hideout/TarkovMonitor";

    internal static string UserAgent =>
        $"TarkovMonitor/{typeof(TarkovMonitorClientIdentity).Assembly.GetName().Version} (+{ProjectUrl})";

    internal static void Apply(HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        client.DefaultRequestHeaders.UserAgent.Clear();
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
    }
}
