using System.Text.Json;

namespace Dorbit.Monitoring;

public static class AlertIngestion
{
    public static ValueTask<Guid> Grafana(JsonElement payload, NotificationPublisher publisher, IEnumerable<string>? types,
        CancellationToken cancellationToken, bool isTest = false)
    {
        if (payload.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Grafana payload must be a JSON object.");
        var title = GetString(payload, "title") ?? "Grafana alert";
        var message = GetString(payload, "message");
        if (message is null && payload.TryGetProperty("commonAnnotations", out var annotations)
            && annotations.ValueKind == JsonValueKind.Object)
            message = GetString(annotations, "summary") ?? GetString(annotations, "description");
        return publisher.PublishAsync(isTest ? "dashboard:grafana" : "grafana", title,
            message ?? payload.GetRawText(), payload, types, cancellationToken, isTest);
    }

    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
