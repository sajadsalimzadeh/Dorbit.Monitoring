namespace Dorbit.Monitoring;

public sealed record DeliveryAttempt(int Number, DateTimeOffset StartedAt, DateTimeOffset? CompletedAt,
    string Status, string? Error, DateTimeOffset? NextRetryAt);
public sealed record DeliveryView(string Type, string Status, IReadOnlyList<DeliveryAttempt> Attempts);
public sealed record QueueItemView(Guid Id, DateTimeOffset CreatedAt, string Source, string Title, string Message,
    string? DataPreview, bool PreviewTruncated, bool IsTest, string Status, DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt, string? Error, IReadOnlyList<DeliveryView> Deliveries);
public sealed record QueueSnapshot(int Capacity, int Waiting, int Processing, long Accepted, long Delivered,
    long Failed, long Rejected, int HistoryLimit, DateTimeOffset StartedAt, IReadOnlyList<QueueItemView> Items);

// Active items are retained until completion; only completed history is evicted. Snapshots never expose mutable lists.
public sealed class QueueMonitor
{
    private readonly object gate = new();
    private readonly Dictionary<Guid, QueueItemView> active = new();
    private readonly Queue<QueueItemView> history = new();
    private readonly int capacity;
    private readonly int historyLimit;
    private readonly DateTimeOffset startedAt = DateTimeOffset.UtcNow;
    private long accepted, delivered, failed, rejected;

    public QueueMonitor(IConfiguration config)
    {
        capacity = config.GetValue("Queue:Capacity", 1000);
        historyLimit = config.GetValue("Dashboard:HistoryLimit", 200);
        if (historyLimit is < 1 or > 2000)
            throw new InvalidOperationException("Dashboard:HistoryLimit must be between 1 and 2000.");
    }

    public bool TryEnqueue(Notification notification, Func<bool> write)
    {
        lock (gate)
        {
            if (!write()) { rejected++; return false; }
            var data = notification.Data?.GetRawText();
            active.Add(notification.Id, new(notification.Id, notification.CreatedAt, Clip(notification.Source, 256),
                Clip(notification.Title, 500), Clip(notification.Message, 4000), data is null ? null : Clip(data, 8000),
                notification.Title.Length > 500 || notification.Message.Length > 4000 || data?.Length > 8000,
                notification.IsTest, "Queued", null, null, null,
                notification.Types.Select(x => new DeliveryView(x, "Pending", [])).ToArray()));
            accepted++;
            return true;
        }
    }

    private static string Clip(string value, int limit) => value.Length > limit ? value[..limit] : value;

    public void Processing(Guid id)
    {
        lock (gate)
            if (active.TryGetValue(id, out var item))
                active[id] = item with { Status = "Processing", StartedAt = DateTimeOffset.UtcNow };
    }

    public void Skip(Guid id, string type) => UpdateDelivery(id, type, delivery => delivery with { Status = "Skipped" });
    public void BeginAttempt(Guid id, string type, int number) => UpdateDelivery(id, type, delivery => delivery with
    {
        Status = "Sending",
        Attempts = delivery.Attempts.Append(new(number, DateTimeOffset.UtcNow, null, "Sending", null, null)).TakeLast(50).ToArray()
    });
    public void EndAttempt(Guid id, string type, string? error, bool retry, TimeSpan delay) => UpdateDelivery(id, type, delivery =>
    {
        var status = error is null ? "Delivered" : retry ? "RetryScheduled" : "Failed";
        var attempts = delivery.Attempts.ToArray();
        if (attempts.Length > 0)
            attempts[^1] = attempts[^1] with { Status = error is null ? "Delivered" : "Failed", Error = error, CompletedAt = DateTimeOffset.UtcNow,
                NextRetryAt = retry ? DateTimeOffset.UtcNow + delay : null };
        return delivery with { Status = status, Attempts = attempts };
    });

    private void UpdateDelivery(Guid id, string type, Func<DeliveryView, DeliveryView> update)
    {
        lock (gate)
            if (active.TryGetValue(id, out var item))
                active[id] = item with { Deliveries = item.Deliveries.Select(x =>
                    x.Type.Equals(type, StringComparison.OrdinalIgnoreCase) ? update(x) : x).ToArray() };
    }

    public void Complete(Guid id, string? error = null, bool interrupted = false)
    {
        lock (gate)
        {
            if (!active.Remove(id, out var item)) return;
            if (error is not null)
                item = item with { Deliveries = item.Deliveries.Select(d => d.Status is "Pending" or "Sending" or "RetryScheduled"
                    ? d with { Status = interrupted ? "Interrupted" : "Failed", Attempts = d.Attempts.Select(a => a.CompletedAt is null
                        ? a with { Status = interrupted ? "Interrupted" : "Failed", Error = error, CompletedAt = DateTimeOffset.UtcNow }
                        : a).ToArray() } : d).ToArray() };
            var success = item.Deliveries.Count(x => x.Status == "Delivered");
            var failure = item.Deliveries.Any(x => x.Status == "Failed");
            var status = interrupted ? "Interrupted" : error is not null ? "Failed" :
                failure && success > 0 ? "PartialFailure" : failure || success == 0 ? "Failed" : "Delivered";
            if (status == "Delivered") delivered++; else failed++;
            history.Enqueue(item with { Status = status, CompletedAt = DateTimeOffset.UtcNow, Error = error });
            while (history.Count > historyLimit) history.Dequeue();
        }
    }

    public QueueSnapshot Snapshot()
    {
        lock (gate) return new(capacity, active.Values.Count(x => x.Status == "Queued"),
            active.Values.Count(x => x.Status == "Processing"), accepted, delivered, failed, rejected, historyLimit,
            startedAt, active.Values.OrderBy(x => x.CreatedAt).Concat(history.Reverse()).ToArray());
    }

    // Error messages and response bodies may contain provider credentials; expose only safe classifications.
    public static string Describe(Exception error) => error switch
    {
        OperationCanceledException => "Timeout",
        HttpRequestException http when http.StatusCode is not null => $"HTTP {(int)http.StatusCode}",
        MailKit.Net.Smtp.SmtpCommandException smtp => $"SMTP {(int)smtp.StatusCode} ({smtp.ErrorCode})",
        MailKit.Security.AuthenticationException => "Authentication failed",
        _ => error.GetType().Name
    };
}
