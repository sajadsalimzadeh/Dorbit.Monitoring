namespace Dorbit.Monitoring.Tests;

public class ConfigurationTests
{
    [Fact]
    public void DuplicateProviderTypesAreRejected()
    {
        var config = RoutingTests.Config(new() { ["Providers:0:Type"] = "http", ["Providers:1:Type"] = "HTTP" });
        Assert.Throws<InvalidOperationException>(() => new ProviderCatalog(config).Validate([new RoutingTests.FakeProvider("http", [])]));
    }
}
