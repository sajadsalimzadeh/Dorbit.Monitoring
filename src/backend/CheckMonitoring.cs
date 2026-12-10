using System.Collections.Concurrent;

namespace Dorbit.Monitoring;

public sealed record CheckRunView(bool Running, DateTimeOffset? LastStarted, DateTimeOffset? LastCompleted,
    DateTimeOffset? NextRun, string Outcome, string? Error);

public sealed class CheckMonitor
{
    private readonly ConcurrentDictionary<string, CheckRunView> runs = new();
    public void Started(string key) => runs.AddOrUpdate(key,
        new CheckRunView(true, DateTimeOffset.UtcNow, null, null, "Running", null),
        (_, old) => old with { Running = true, LastStarted = DateTimeOffset.UtcNow, NextRun = null });
    public void Finished(string key, TimeSpan interval, string outcome, string? error = null) =>
        runs.AddOrUpdate(key, new CheckRunView(false, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow + interval, outcome, error),
            (_, old) => old with { Running = false, LastCompleted = DateTimeOffset.UtcNow,
                NextRun = outcome == "Stopped" ? null : DateTimeOffset.UtcNow + interval, Outcome = outcome, Error = error });
    public CheckRunView? Get(string key) => runs.GetValueOrDefault(key);
}
