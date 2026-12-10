using System.Text.Json;
using System.Threading.Channels;
using System.Runtime.CompilerServices;

namespace Dorbit.Monitoring;

public sealed record Notification(Guid Id, DateTimeOffset CreatedAt, string Source, string Title,
    string Message, JsonElement? Data, IReadOnlyList<string> Types, bool IsTest = false);

public interface INotificationProvider
{
    string Type { get; }
    Task SendAsync(Notification notification, IConfiguration settings, CancellationToken cancellationToken);
}

public sealed class ProviderCatalog
{
    public IReadOnlyList<ProviderRegistration> Providers { get; }
    public ProviderCatalog(IConfiguration configuration)
    {
        Providers = configuration.GetSection("Providers").GetChildren().Select(section =>
            new ProviderRegistration(section["Type"] ?? "", section.GetValue("Enabled", true),
                section.GetSection("Retry").Get<RetryOptions>() ?? new(), section.GetSection("Settings"))).ToArray();
    }
    public void Validate(IEnumerable<INotificationProvider> handlers)
    {
        var types = handlers.Select(x => x.Type).ToArray();
        if (types.Any(string.IsNullOrWhiteSpace) || types.Distinct(StringComparer.OrdinalIgnoreCase).Count() != types.Length)
            throw new InvalidOperationException("Registered provider Types must be nonempty and unique.");
        if (Providers.Select(x => x.Type).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Providers.Count)
            throw new InvalidOperationException("Providers configuration contains duplicate Types.");
        foreach (var provider in Providers)
        {
            if (!types.Contains(provider.Type, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException($"No registered handler for provider '{provider.Type}'.");
            if (provider.Retry.MaxAttempts < 1 || provider.Retry.Delay < TimeSpan.Zero || provider.Retry.Timeout <= TimeSpan.Zero)
                throw new InvalidOperationException($"Invalid retry settings for '{provider.Type}'.");
        }
    }
}
public sealed record ProviderRegistration(string Type, bool Enabled, RetryOptions Retry, IConfiguration Settings);
public sealed class RetryOptions
{
    // Total number of attempts, including the first one.
    public int MaxAttempts { get; set; } = 3;
    public TimeSpan Delay { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
}
public interface INotificationQueue
{
    bool TryEnqueue(Notification notification);
    IAsyncEnumerable<Notification> ReadAllAsync(CancellationToken cancellationToken);
}
public sealed class NotificationQueue : INotificationQueue
{
    private readonly Channel<Notification> channel;
    private readonly QueueMonitor monitor;
    public NotificationQueue(IConfiguration config, QueueMonitor? monitor = null)
    {
        this.monitor = monitor ?? new QueueMonitor(config);
        var capacity = config.GetValue("Queue:Capacity", 1000);
        if (capacity < 1) throw new InvalidOperationException("Queue:Capacity must be positive.");
        channel = Channel.CreateBounded<Notification>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait
        });
    }
    public bool TryEnqueue(Notification notification) => monitor.TryEnqueue(notification, () => channel.Writer.TryWrite(notification));
    public async IAsyncEnumerable<Notification> ReadAllAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var notification in channel.Reader.ReadAllAsync(cancellationToken))
        {
            monitor.Processing(notification.Id);
            yield return notification;
        }
    }
}
public sealed class QueueFullException : Exception;
public sealed class NotificationPublisher(INotificationQueue queue, ProviderCatalog catalog)
{
    public ValueTask<Guid> PublishAsync(string source, string title, string message,
        JsonElement? data = null, IEnumerable<string>? types = null, CancellationToken cancellationToken = default,
        bool isTest = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var targets = (types ?? catalog.Providers.Where(x => x.Enabled).Select(x => x.Type))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (targets.Length == 0) throw new ArgumentException("At least one destination is required.");
        foreach (var type in targets)
            if (!catalog.Providers.Any(x => x.Type.Equals(type, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"Unknown provider Type '{type}'.");
        if (!isTest && !catalog.Providers.Any(x => x.Enabled && targets.Contains(x.Type, StringComparer.OrdinalIgnoreCase)))
            throw new ArgumentException("No selected destination is enabled.");
        var notification = new Notification(Guid.NewGuid(), DateTimeOffset.UtcNow, source, title,
            message, data?.Clone(), Array.AsReadOnly(targets), isTest);
        if (!queue.TryEnqueue(notification)) throw new QueueFullException();
        return ValueTask.FromResult(notification.Id);
    }
}
public sealed class NotificationDispatcher(IEnumerable<INotificationProvider> providers, ProviderCatalog catalog,
    ILogger<NotificationDispatcher> logger, QueueMonitor? monitor = null)
{
    private readonly Dictionary<string, INotificationProvider> handlers =
        providers.ToDictionary(x => x.Type, StringComparer.OrdinalIgnoreCase);
    public async Task DispatchAsync(Notification notification, CancellationToken ct)
    {
        foreach (var skipped in catalog.Providers.Where(x => !x.Enabled && !notification.IsTest &&
                     notification.Types.Contains(x.Type, StringComparer.OrdinalIgnoreCase)))
            monitor?.Skip(notification.Id, skipped.Type);
        foreach (var registration in catalog.Providers.Where(x => (x.Enabled || notification.IsTest) &&
                     notification.Types.Contains(x.Type, StringComparer.OrdinalIgnoreCase)))
        {
            var handler = handlers[registration.Type];
            for (var attempt = 1; attempt <= registration.Retry.MaxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(registration.Retry.Timeout);
                try
                {
                    monitor?.BeginAttempt(notification.Id, registration.Type, attempt);
                    await handler.SendAsync(notification, registration.Settings, timeout.Token);
                    monitor?.EndAttempt(notification.Id, registration.Type, null, false, TimeSpan.Zero);
                    logger.LogDebug("Notification {Id} delivered to {Type}", notification.Id, registration.Type);
                    break;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    monitor?.EndAttempt(notification.Id, registration.Type, QueueMonitor.Describe(ex),
                        attempt < registration.Retry.MaxAttempts, registration.Retry.Delay);
                    logger.LogWarning("Notification {Id}, provider {Type}, attempt {Attempt}/{Max} failed ({ErrorType})",
                        notification.Id, registration.Type, attempt, registration.Retry.MaxAttempts, ex.GetType().Name);
                    if (attempt < registration.Retry.MaxAttempts)
                        await Task.Delay(registration.Retry.Delay, ct);
                    else
                        logger.LogError("Notification {Id} exhausted attempts for {Type}; continuing to next provider",
                            notification.Id, registration.Type);
                }
            }
        }
    }
}
public sealed class NotificationWorker(INotificationQueue queue, IServiceScopeFactory scopes,
    ILogger<NotificationWorker> logger, ILoggerFactory loggerFactory, QueueMonitor monitor) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lifecycle = loggerFactory.CreateLogger("Dorbit.Monitoring.Lifecycle");
        lifecycle.LogInformation("Notification worker started");
        try
        {
            await foreach (var notification in queue.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<NotificationDispatcher>().DispatchAsync(notification, stoppingToken);
                    monitor.Complete(notification.Id);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    monitor.Complete(notification.Id, "Service stopped", interrupted: true);
                    break;
                }
                catch (Exception ex)
                {
                    monitor.Complete(notification.Id, QueueMonitor.Describe(ex));
                    logger.LogError("Dispatch of {Id} failed ({ErrorType})", notification.Id, ex.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally { lifecycle.LogInformation("Notification worker stopped"); }
    }
}
