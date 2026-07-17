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

        Assert.IsType<ClientSettingsSection>(section);
    }
}
