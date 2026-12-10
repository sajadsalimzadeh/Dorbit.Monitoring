namespace Dorbit.Monitoring;

public interface IPeriodicCheck
{
    string Type { get; }
    void Validate(IConfiguration settings) { }
    Task CheckAsync(IConfiguration settings, NotificationPublisher publisher, CancellationToken cancellationToken);
}

// Every registration has an independent, non-overlapping loop and a fresh DI scope per run.
public sealed class PeriodicCheckWorker(IServiceScopeFactory scopes, IConfiguration configuration,
    ILogger<PeriodicCheckWorker> logger, CheckMonitor? monitor = null) : BackgroundService
{
    private IConfigurationSection[] registrations = [];

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        // Keep validated settings stable for the lifetime of these loops; apply edits on restart.
        var snapshot = new ConfigurationBuilder().AddInMemoryCollection(configuration.AsEnumerable()).Build();
        registrations = snapshot.GetSection("Checks").GetChildren()
            .Where(x => x.GetValue("Enabled", true)).ToArray();
        await using var scope = scopes.CreateAsyncScope();
        var handlers = scope.ServiceProvider.GetServices<IPeriodicCheck>().ToArray();
        if (handlers.Any(x => string.IsNullOrWhiteSpace(x.Type)) ||
            handlers.Select(x => x.Type).Distinct(StringComparer.OrdinalIgnoreCase).Count() != handlers.Length)
            throw new InvalidOperationException("Periodic check Types must be nonempty and unique.");
        foreach (var registration in registrations)
        {
            var handler = handlers.SingleOrDefault(x => x.Type.Equals(registration["Type"], StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"No check handler for '{registration["Type"]}'.");
            ValidateDuration(registration, "Interval");
            ValidateDuration(registration, "Timeout");
            handler.Validate(registration.GetSection("Settings"));
        }
        await base.StartAsync(cancellationToken);
    }

    private static void ValidateDuration(IConfiguration registration, string name)
    {
        var duration = registration.GetValue<TimeSpan>(name);
        if (duration <= TimeSpan.Zero || duration.TotalMilliseconds > uint.MaxValue - 1)
            throw new InvalidOperationException($"Check {name} must be positive and at most 49 days.");
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(registrations.Select(x => RunAsync(x, stoppingToken)));

    private async Task RunAsync(IConfigurationSection registration, CancellationToken stoppingToken)
    {
        using var lifecycleScope = scopes.CreateScope();
        var lifecycle = lifecycleScope.ServiceProvider.GetRequiredService<ILoggerFactory>()
            .CreateLogger("Dorbit.Monitoring.Lifecycle");
        lifecycle.LogInformation("Check {Check} ({Type}) started with interval {Interval}",
            registration.Path, registration["Type"], registration["Interval"]);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    monitor?.Started(registration.Path);
                    await using var scope = scopes.CreateAsyncScope();
                    var check = scope.ServiceProvider.GetServices<IPeriodicCheck>()
                        .Single(x => x.Type.Equals(registration["Type"], StringComparison.OrdinalIgnoreCase));
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    timeout.CancelAfter(registration.GetValue<TimeSpan>("Timeout"));
                    await check.CheckAsync(registration.GetSection("Settings"),
                        scope.ServiceProvider.GetRequiredService<NotificationPublisher>(), timeout.Token);
                    monitor?.Finished(registration.Path, registration.GetValue<TimeSpan>("Interval"), "Success");
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    monitor?.Finished(registration.Path, TimeSpan.Zero, "Stopped");
                    break;
                }
                catch (OperationCanceledException)
                {
                    monitor?.Finished(registration.Path, registration.GetValue<TimeSpan>("Interval"), "Timeout", "Timeout");
                    logger.LogWarning("Check {Check} ({Type}) timed out", registration.Path, registration["Type"]);
                }
                catch (Exception ex)
                {
                    monitor?.Finished(registration.Path, registration.GetValue<TimeSpan>("Interval"), "Failed", QueueMonitor.Describe(ex));
                    // Remote exception messages/bodies can contain credentials. Log only the safe classification.
                    logger.LogError("Check {Check} ({Type}) failed ({ErrorType}); will retry after its interval",
                        registration.Path, registration["Type"], ex.GetType().Name);
                }
                await Task.Delay(registration.GetValue<TimeSpan>("Interval"), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally { lifecycle.LogInformation("Check {Check} ({Type}) stopped", registration.Path, registration["Type"]); }
    }
}
