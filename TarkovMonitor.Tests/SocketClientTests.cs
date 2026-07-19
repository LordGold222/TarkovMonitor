using System.Text;
using Xunit;

namespace TarkovMonitor.Tests;

public class SocketClientTests
{
    [Theory]
    [InlineData("{\"type\":\"ping\"}", true)]
    [InlineData("{\"value\":1,\"type\":\"ping\"}", true)]
    [InlineData("{\"type\":\"pong\"}", false)]
    [InlineData("{\"message\":\"ping\"}", false)]
    public void IsPing_ReadsMessageTypeWithoutBuildingJsonTree(string json, bool expected)
    {
        Assert.Equal(expected, SocketClient.IsPing(Encoding.UTF8.GetBytes(json)));
    }
}
