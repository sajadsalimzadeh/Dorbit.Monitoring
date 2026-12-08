using Microsoft.Extensions.Logging.Abstractions;

namespace Dorbit.Monitoring.Tests;

public class QueueMonitoringTests
{
    [Fact]
    public async Task TracksWaitingProcessingAndRejectedCounts_AndBoundsOnlyCompletedHistory()
    {
        var config = RoutingTests.Config(new() { ["Queue:Capacity"] = "1", ["Dashboard:HistoryLimit"] = "1" });
        var monitor = new QueueMonitor(config);
        var queue = new NotificationQueue(config, monitor);
        var first = RoutingTests.Message("http");
        var second = RoutingTests.Message("http");
        Assert.True(queue.TryEnqueue(first));
        Assert.False(queue.TryEnqueue(second));
        Assert.Equal(1, monitor.Snapshot().Waiting);
        Assert.Equal(1, monitor.Snapshot().Rejected);
        await using var reader = queue.ReadAllAsync(CancellationToken.None).GetAsyncEnumerator();
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal(0, monitor.Snapshot().Waiting);
        Assert.Equal(1, monitor.Snapshot().Processing);
        Assert.True(queue.TryEnqueue(second));
        monitor.BeginAttempt(first.Id, "http", 1);
        monitor.EndAttempt(first.Id, "http", null, false, TimeSpan.Zero);
        monitor.Complete(first.Id);
        Assert.Equal(2, monitor.Snapshot().Items.Count);
        Assert.True(await reader.MoveNextAsync());
        monitor.BeginAttempt(second.Id, "http", 1);
        monitor.EndAttempt(second.Id, "http", "HTTP 500", false, TimeSpan.Zero);
        monitor.Complete(second.Id);
        var snapshot = monitor.Snapshot();
        Assert.Equal(second.Id, Assert.Single(snapshot.Items).Id);
        Assert.Equal(2, snapshot.Accepted);
        Assert.Equal(1, snapshot.Delivered);
        Assert.Equal(1, snapshot.Failed);
    }

    [Fact]
    public async Task DisabledProviderRemainsSkippedForNormalNotifications()
    {
        var config = RoutingTests.Config(new()
        {
            ["Providers:0:Type"] = "http", ["Providers:1:Type"] = "email", ["Providers:1:Enabled"] = "false"
        });
        var monitor = new QueueMonitor(config);
        var queue = new NotificationQueue(config, monitor);
        var catalog = new ProviderCatalog(config);
        var calls = new List<string>();
        var publisher = new NotificationPublisher(queue, catalog);
        var id = await publisher.PublishAsync("api", "t", "m", types: ["http", "email"]);
        await using var reader = queue.ReadAllAsync(CancellationToken.None).GetAsyncEnumerator();
        Assert.True(await reader.MoveNextAsync());
        await new NotificationDispatcher([new RoutingTests.FakeProvider("http", calls), new RoutingTests.FakeProvider("email", calls)],
            catalog, NullLogger<NotificationDispatcher>.Instance, monitor).DispatchAsync(reader.Current, CancellationToken.None);
        monitor.Complete(id);
        var item = Assert.Single(monitor.Snapshot().Items);
        Assert.Equal("Delivered", item.Status);
        Assert.Equal("Skipped", item.Deliveries.Single(x => x.Type == "email").Status);
        Assert.Equal(["http"], calls);
    }
}
