using Xunit;

namespace TarkovMonitor.Tests;

public sealed class MapOverlayHotkeyTests
{
    [Theory]
    [InlineData("ctrl+shift+m", "Ctrl+Shift+M")]
    [InlineData("Alt+Ctrl+1", "Ctrl+Alt+1")]
    [InlineData("win+F12", "Win+F12")]
    public void ParsesAndNormalizesSupportedShortcuts(string value, string expected)
    {
        Assert.True(MapOverlayHotkeyBinding.TryParse(value, out var binding, out var error), error);
        Assert.Equal(expected, binding.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("M")]
    [InlineData("Ctrl")]
    [InlineData("Ctrl+M+Z")]
    public void RejectsInvalidShortcuts(string value)
    {
        Assert.False(MapOverlayHotkeyBinding.TryParse(value, out _, out var error));
        Assert.NotEmpty(error);
    }

    [Fact]
    public void ConfigurationRejectsDuplicateActions()
    {
        Assert.False(MapOverlayHotkeyConfiguration.TryCreate(
            "Ctrl+Shift+M",
            "Ctrl+Shift+M",
            "Ctrl+Shift+Alt+L",
            out _,
            out var error));
        Assert.Contains("different shortcut", error);
    }

    [Fact]
    public void DefaultsMatchDocumentedBindings()
    {
        var defaults = MapOverlayHotkeyConfiguration.Defaults;
        Assert.Equal("Ctrl+Shift+M", defaults.Move.ToString());
        Assert.Equal("Ctrl+Shift+Z", defaults.Zoom.ToString());
        Assert.Equal("Ctrl+Shift+Alt+L", defaults.LargeMap.ToString());
    }
}
