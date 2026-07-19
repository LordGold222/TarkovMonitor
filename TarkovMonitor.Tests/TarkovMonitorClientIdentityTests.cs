using Xunit;

namespace TarkovMonitor.Tests;

public sealed class TarkovMonitorClientIdentityTests
{
    [Fact]
    public void UserAgentIdentifiesVersionAndProject()
    {
        var version = typeof(TarkovDev).Assembly.GetName().Version;

        Assert.Equal(
            $"TarkovMonitor/{version} (+https://github.com/the-hideout/TarkovMonitor)",
            TarkovMonitorClientIdentity.UserAgent);
    }

    [Fact]
    public void ApplyReplacesExistingUserAgent()
    {
        using var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LegacyClient/1.0");

        TarkovMonitorClientIdentity.Apply(client);

        Assert.Equal(
            TarkovMonitorClientIdentity.UserAgent,
            client.DefaultRequestHeaders.UserAgent.ToString());
    }
}
