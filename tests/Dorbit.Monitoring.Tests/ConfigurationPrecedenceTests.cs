using Microsoft.AspNetCore.Builder;

namespace Dorbit.Monitoring.Tests;

public class ConfigurationPrecedenceTests
{
    [Fact]
    public void CustomJsonOverridesEnvironmentJson_EnvironmentVariablesAndCliRemainLast()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"monitoring-config-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var variable = $"MonitoringTest_{Guid.NewGuid():N}";
        try
        {
            File.WriteAllText(Path.Combine(directory, "appsettings.json"), "{\"Probe\":\"base\",\"BaseOnly\":\"base\"}");
            File.WriteAllText(Path.Combine(directory, "appsettings.Production.json"), "{\"Probe\":\"production\",\"EnvironmentOnly\":\"production\"}");
            File.WriteAllText(Path.Combine(directory, "appsettings.custom.json"), $"{{\"Probe\":\"custom\",\"{variable}\":\"custom\"}}");
            Environment.SetEnvironmentVariable(variable, "env");
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ContentRootPath = directory, EnvironmentName = "Production", Args = []
            });
            builder.Configuration.AddCustomOverrides([]);
            Assert.Equal("base", builder.Configuration["BaseOnly"]);
            Assert.Equal("production", builder.Configuration["EnvironmentOnly"]);
            Assert.Equal("custom", builder.Configuration["Probe"]);
            Assert.Equal("env", builder.Configuration[variable]);
            builder.Configuration.AddCustomOverrides(["--Probe", "cli"]);
            Assert.Equal("cli", builder.Configuration["Probe"]);
            // Dispose file watchers before removing this test's temporary directory.
            ((IDisposable)builder.Configuration).Dispose();
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
            Directory.Delete(directory, recursive: true);
        }
    }
}
