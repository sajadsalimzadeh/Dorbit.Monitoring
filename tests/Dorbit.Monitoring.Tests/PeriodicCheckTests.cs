using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dorbit.Monitoring.Tests;

public class PeriodicCheckTests
{
    [Fact]
    public async Task SlowCheckDoesNotDelayOtherChecks_TimeoutCancels_AndRunsUseFreshScopes()
    {
        var config = RoutingTests.Config(new()
        {
            ["Checks:0:Type"] = "slow", ["Checks:0:Interval"] = "01:00:00", ["Checks:0:Timeout"] = "00:00:00.150",
            ["Checks:1:Type"] = "fast", ["Checks:1:Interval"] = "00:00:00.010", ["Checks:1:Timeout"] = "00:00:01"
        });
        var slowStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fastRan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timedOut = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var instances = new HashSet<Guid>();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddSingleton<ProviderCatalog>();
        services.AddSingleton<INotificationQueue, ApiTests.CaptureQueue>();
        services.AddSingleton<NotificationPublisher>();
        services.AddScoped<IPeriodicCheck>(_ => new DelegateCheck("slow", async ct =>
        {
            slowStarted.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
            catch (OperationCanceledException) { timedOut.TrySetResult(); throw; }
        }));
        services.AddScoped<IPeriodicCheck>(_ =>
        {
            var id = Guid.NewGuid();
            return new DelegateCheck("fast", async ct =>
            {
                await slowStarted.Task.WaitAsync(ct);
                instances.Add(id);
                if (instances.Count >= 2 && !timedOut.Task.IsCompleted) fastRan.TrySetResult();
            });
        });
        await using var container = services.BuildServiceProvider();
        using var worker = new PeriodicCheckWorker(container.GetRequiredService<IServiceScopeFactory>(), config,
            NullLogger<PeriodicCheckWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);
        try { await Task.WhenAll(fastRan.Task, timedOut.Task).WaitAsync(TimeSpan.FromSeconds(5)); }
        finally { await worker.StopAsync(CancellationToken.None); }
        Assert.True(instances.Count >= 2);
    }

    [Theory]
    [InlineData("Interval", "00:00:00")]
    [InlineData("Timeout", "-00:00:01")]
    [InlineData("Type", "unknown")]
    public async Task InvalidRegistrationFailsAtStartup(string key, string value)
    {
        var config = RoutingTests.Config(new()
        {
            ["Checks:0:Type"] = "test", ["Checks:0:Interval"] = "00:01:00", ["Checks:0:Timeout"] = "00:00:30"
        });
        config[$"Checks:0:{key}"] = value;
        var services = new ServiceCollection();
        services.AddScoped<IPeriodicCheck>(_ => new DelegateCheck("test", _ => Task.CompletedTask));
        await using var container = services.BuildServiceProvider();
        using var worker = new PeriodicCheckWorker(container.GetRequiredService<IServiceScopeFactory>(), config,
            NullLogger<PeriodicCheckWorker>.Instance);
        await Assert.ThrowsAsync<InvalidOperationException>(() => worker.StartAsync(CancellationToken.None));
    }

    private sealed class DelegateCheck(string type, Func<CancellationToken, Task> run) : IPeriodicCheck
    {
        public string Type => type;
        public Task CheckAsync(IConfiguration settings, NotificationPublisher publisher, CancellationToken cancellationToken) => run(cancellationToken);
    }

    [Fact]
    public async Task RunsEnabledChecks_ContinuesAfterFailure_AndPublishesThresholdAlert()
    {
        var config = RoutingTests.Config(new()
        {
            ["Providers:0:Type"] = "http",
            ["Checks:0:Type"] = "broken", ["Checks:0:Interval"] = "01:00:00",
            ["Checks:0:Timeout"] = "00:00:30", ["Checks:1:Timeout"] = "00:00:30",
            ["Checks:1:Type"] = "balance", ["Checks:1:Interval"] = "01:00:00",
            ["Checks:1:Settings:Threshold"] = "100", ["Checks:1:Settings:Types:0"] = "http",
            ["Checks:2:Type"] = "disabled", ["Checks:2:Enabled"] = "false"
        });
        var calls = new List<string>();
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var queue = new ApiTests.CaptureQueue();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddSingleton<ProviderCatalog>();
        services.AddSingleton<INotificationQueue>(queue);
        services.AddSingleton<NotificationPublisher>();
        services.AddScoped<IPeriodicCheck>(_ => new BrokenCheck(calls));
        services.AddScoped<IPeriodicCheck>(_ => new BalanceCheck(calls, complete));
        await using var container = services.BuildServiceProvider();
        using var worker = new PeriodicCheckWorker(container.GetRequiredService<IServiceScopeFactory>(), config,
            NullLogger<PeriodicCheckWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);
        try { await complete.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
        finally { await worker.StopAsync(CancellationToken.None); }
        Assert.Equal(["broken", "balance"], calls);
        var alert = Assert.Single(queue.Items);
        Assert.Equal("balance", alert.Source);
        Assert.Equal(["http"], alert.Types);
    }

    private sealed class BrokenCheck(List<string> calls) : IPeriodicCheck
    {
        public string Type => "broken";
        public Task CheckAsync(IConfiguration settings, NotificationPublisher publisher, CancellationToken cancellationToken)
        {
            calls.Add(Type);
            throw new InvalidOperationException("failed check");
        }
    }
    private sealed class BalanceCheck(List<string> calls, TaskCompletionSource complete) : IPeriodicCheck
    {
        public string Type => "balance";
        public async Task CheckAsync(IConfiguration settings, NotificationPublisher publisher, CancellationToken cancellationToken)
        {
            calls.Add(Type);
            const decimal balance = 20;
            if (balance < settings.GetValue<decimal>("Threshold"))
                await publisher.PublishAsync(Type, "Low credit", $"Balance: {balance}",
                    types: settings.GetSection("Types").Get<string[]>(), cancellationToken: cancellationToken);
            complete.TrySetResult();
        }
    }
}
