namespace Dorbit.Monitoring;

public static class ConfigurationExtensions
{
    public static IConfigurationBuilder AddCustomOverrides(this IConfigurationBuilder configuration, string[] args) =>
        configuration.AddJsonFile("appsettings.custom.json", optional: true, reloadOnChange: false)
            .AddEnvironmentVariables().AddCommandLine(args);
}
