using System.Text.Json.Nodes;
using Xunit;

namespace TarkovMonitor.Tests;

public sealed class ScreenshotKeyBindingTests
{
    [Fact]
    public void AcceptsKeyboardChord()
    {
        Assert.NotNull(ScreenshotKeyBinding.TryParse(Settings("LeftControl", "F12")));
    }

    [Fact]
    public void RejectsSysReqAndMultipleOrdinaryKeys()
    {
        Assert.Null(ScreenshotKeyBinding.TryParse(Settings("SysReq")));
        Assert.Null(ScreenshotKeyBinding.TryParse(Settings("F11", "F12")));
    }

    private static JsonNode Settings(params string[] keys) => JsonNode.Parse(
        "{\"keyBindings\":[{\"keyName\":\"MakeScreenshot\",\"variants\":[{\"isAxis\":false,\"keyCode\":[" +
        string.Join(",", keys.Select(key => $"\"{key}\"")) +
        "]}]}]}")!;
}
