using System.Configuration;
using Xunit;

namespace TarkovMonitor.Tests;

public sealed class ApplicationConfigurationTests
{
    [Fact]
    public void AppConfig_UserSettingsSection_IsLoadable()
    {
        var configPath = Path.Combine(AppContext.BaseDirectory, "TarkovMonitor.App.config");
        Assert.True(File.Exists(configPath), $"Test configuration was not copied to {configPath}.");

        var map = new ExeConfigurationFileMap
        {
            ExeConfigFilename = configPath,
        };

        var configuration = ConfigurationManager.OpenMappedExeConfiguration(
            map,
            ConfigurationUserLevel.None);
        var section = configuration.GetSection("userSettings/TarkovMonitor.Properties.Settings");

        var settings = Assert.IsType<ClientSettingsSection>(section);
        Assert.Equal("Ctrl+Shift+M", settings.Settings.Get("mapOverlayMoveHotkey").Value.ValueXml.InnerText);
        Assert.Equal("Ctrl+Shift+Z", settings.Settings.Get("mapOverlayZoomHotkey").Value.ValueXml.InnerText);
        Assert.Equal("Ctrl+Shift+Alt+L", settings.Settings.Get("mapOverlayLargeHotkey").Value.ValueXml.InnerText);
        Assert.Equal("False", settings.Settings.Get("mapOverlayShowQuests").Value.ValueXml.InnerText);
    }
}
