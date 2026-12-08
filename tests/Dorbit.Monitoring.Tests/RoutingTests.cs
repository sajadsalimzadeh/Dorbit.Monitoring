using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dorbit.Monitoring.Tests;

public class RoutingTests
{
    internal static IConfiguration Config(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    internal static Notification Message(params string[] types) =>
        new(Guid.NewGuid(), DateTimeOffset.UtcNow, "test", "Title", "Message", null, types);

    [Fact]
    public async Task RespectsConfigOrder_RetriesFailure_ContinuesToNext_SkipsDisabledAndUnselected()
    {
        var config = Config(new()
        {
            ["Providers:0:Type"] = "slack", ["Providers:0:Retry:MaxAttempts"] = "2",
            ["Providers:0:Retry:Delay"] = "00:00:00", ["Providers:0:Settings:marker"] = "slack-settings",
            ["Providers:1:Type"] = "http", ["Providers:1:Settings:marker"] = "http-settings",
            ["Providers:2:Type"] = "email", ["Providers:2:Enabled"] = "false", ["Providers:3:Type"] = "other"
        });
        var calls = new List<string>();
        var slack = new FakeProvider("slack", calls, fail: true);
        var http = new FakeProvider("http", calls);
        INotificationProvider[] handlers = [http, new FakeProvider("email", calls), slack, new FakeProvider("other", calls)];
        var catalog = new ProviderCatalog(config);
        catalog.Validate(handlers);
        await new NotificationDispatcher(handlers, catalog, NullLogger<NotificationDispatcher>.Instance)
            .DispatchAsync(Message("HTTP", "slack", "email"), CancellationToken.None);
        Assert.Equal(["slack", "slack", "http"], calls);
        Assert.Equal("slack-settings", slack.SettingsMarker);
        Assert.Equal("http-settings", http.SettingsMarker);
    }

    [Fact]
    public async Task OneQueueItem_HasAllDistinctDestinations_AndOwnsItsPayload()
    {
        var config = Config(new() { ["Providers:0:Type"] = "http", ["Providers:1:Type"] = "slack" });
        var queue = new NotificationQueue(config);
        var publisher = new NotificationPublisher(queue, new ProviderCatalog(config));
        Guid id;
        using (var document = JsonDocument.Parse("{\"balance\":12}"))
            id = await publisher.PublishAsync("test", "Credit", "Low", document.RootElement, ["http", "slack", "HTTP"]);
        await using var reader = queue.ReadAllAsync(CancellationToken.None).GetAsyncEnumerator();
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal(id, reader.Current.Id);
        Assert.Equal(["http", "slack"], reader.Current.Types);
        Assert.Equal(12, reader.Current.Data!.Value.GetProperty("balance").GetInt32());
    }

    [Fact]
    public async Task RejectsUnknownAndDisabledDestinations_AndReportsFullQueue()
    {
        var config = Config(new()
        {
            ["Queue:Capacity"] = "1", ["Providers:0:Type"] = "http",
            ["Providers:1:Type"] = "email", ["Providers:1:Enabled"] = "false"
        });
        var publisher = new NotificationPublisher(new NotificationQueue(config), new ProviderCatalog(config));
        await Assert.ThrowsAsync<ArgumentException>(() => publisher.PublishAsync("test", "t", "m", types: ["missing"]).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => publisher.PublishAsync("test", "t", "m", types: ["email"]).AsTask());
        await publisher.PublishAsync("test", "t", "m");
        await Assert.ThrowsAsync<QueueFullException>(() => publisher.PublishAsync("test", "t", "m").AsTask());
    }

    [Fact]
    public async Task SuccessIsNotRetried_AndNewProviderNeedsNoRoutingChange()
    {
        var config = Config(new() { ["Providers:0:Type"] = "sms" });
        var calls = new List<string>();
        INotificationProvider[] handlers = [new FakeProvider("sms", calls)];
        var catalog = new ProviderCatalog(config);
        catalog.Validate(handlers);
        await new NotificationDispatcher(handlers, catalog, NullLogger<NotificationDispatcher>.Instance)
            .DispatchAsync(Message("sms"), CancellationToken.None);
        Assert.Equal(["sms"], calls);
    }

    [Fact]
    public async Task CancellationStopsRetriesAndFollowingProviders()
    {
        var config = Config(new()
        {
            ["Providers:0:Type"] = "http", ["Providers:0:Retry:Delay"] = "00:01:00", ["Providers:1:Type"] = "email"
        });
        using var cts = new CancellationTokenSource();
        var calls = new List<string>();
        var handler = new FakeProvider("http", calls, fail: true, onCall: () => cts.Cancel());
        var dispatcher = new NotificationDispatcher([handler, new FakeProvider("email", calls)],
            new ProviderCatalog(config), NullLogger<NotificationDispatcher>.Instance);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dispatcher.DispatchAsync(Message("http", "email"), cts.Token));
        Assert.Equal(["http"], calls);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    public void RejectsInvalidAttemptCount(string count)
    {
        var catalog = new ProviderCatalog(Config(new() { ["Providers:0:Type"] = "http", ["Providers:0:Retry:MaxAttempts"] = count }));
        Assert.Throws<InvalidOperationException>(() => catalog.Validate([new FakeProvider("http", [])]));
    }

    internal sealed class FakeProvider(string type, List<string> calls, bool fail = false, Action? onCall = null) : INotificationProvider
    {
        public string Type => type;
        public string? SettingsMarker { get; private set; }
        public Task SendAsync(Notification notification, IConfiguration settings, CancellationToken cancellationToken)
        {
            calls.Add(Type);
            SettingsMarker = settings["marker"];
            onCall?.Invoke();
            if (fail) throw new HttpRequestException("test failure");
            return Task.CompletedTask;
        }
    }
}
