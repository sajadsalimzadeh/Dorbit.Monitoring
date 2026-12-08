using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace Dorbit.Monitoring;

// Singleton state survives fresh check scopes; each configured registration has its own key.
public sealed class CreditAlertState
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> lastAlerts = new();
    public bool IsDue(string key, DateTimeOffset now, TimeSpan reminder) =>
        !lastAlerts.TryGetValue(key, out var previous) || now - previous >= reminder;
    public void MarkSent(string key, DateTimeOffset now) => lastAlerts[key] = now;
    public void Reset(string key) => lastAlerts.TryRemove(key, out _);
    public DateTimeOffset? LastSent(string key) => lastAlerts.TryGetValue(key, out var value) ? value : null;
}

public sealed record CreditEvaluation(string Status, decimal Credit, decimal Threshold, Guid? NotificationId,
    DateTimeOffset EvaluatedAt, DateTimeOffset? NextReminderAt);

public sealed class MeliPayamakCredit(IHttpClientFactory clients, CreditAlertState state,
    TimeProvider time, ProviderCatalog catalog, ILogger<MeliPayamakCredit> logger) : IPeriodicCheck
{
    public string Type => "MeliPayamakCredit";
    private static readonly XNamespace Soap = "http://schemas.xmlsoap.org/soap/envelope/";
    private static readonly XNamespace Api = "http://tempuri.org/";

    public void Validate(IConfiguration settings)
    {
        foreach (var name in new[] { "Username", "Password", "TargetUsername" })
            if (string.IsNullOrWhiteSpace(settings[name]))
                throw new InvalidOperationException($"MeliPayamakCredit {name} is required.");
        if (!Uri.TryCreate(settings["Endpoint"], UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(endpoint.UserInfo) ||
            !string.IsNullOrEmpty(endpoint.Query))
            throw new InvalidOperationException("MeliPayamakCredit Endpoint must be an HTTPS URL without credentials or query.");
        ValidateAlertSettings(settings);
    }

    public void ValidateAlertSettings(IConfiguration settings, bool isTest = false)
    {
        if (settings.GetValue<decimal>("Threshold") <= 0 || settings.GetValue<TimeSpan>("ReminderInterval") <= TimeSpan.Zero)
            throw new InvalidOperationException("MeliPayamakCredit Threshold and ReminderInterval must be positive.");
        var types = settings.GetSection("Types").Get<string[]>();
        if (types is not { Length: > 0 } || types.Any(type =>
                !catalog.Providers.Any(x => x.Type.Equals(type, StringComparison.OrdinalIgnoreCase))) ||
            (!isTest && !catalog.Providers.Any(x => x.Enabled && types.Contains(x.Type, StringComparer.OrdinalIgnoreCase))))
            throw new InvalidOperationException("MeliPayamakCredit Types must select known providers, with at least one enabled.");
    }

    public async Task CheckAsync(IConfiguration settings, NotificationPublisher publisher, CancellationToken cancellationToken)
    {
        var envelope = new XDocument(new XElement(Soap + "Envelope",
            new XAttribute(XNamespace.Xmlns + "soap", Soap),
            new XElement(Soap + "Body", new XElement(Api + "GetUserCredit",
                new XElement(Api + "username", settings["Username"]),
                new XElement(Api + "password", settings["Password"]),
                new XElement(Api + "targetUsername", settings["TargetUsername"])))));
        using var request = new HttpRequestMessage(HttpMethod.Post, settings["Endpoint"]);
        request.Headers.Add("SOAPAction", "\"http://tempuri.org/GetUserCredit\"");
        request.Content = new StringContent(envelope.ToString(), Encoding.UTF8, "text/xml");
        using var response = await clients.CreateClient("melipayamak").SendAsync(request,
            HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[65537];
        var length = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken);
        if (length == buffer.Length)
            throw new InvalidOperationException("MeliPayamakCredit response exceeds 64 KiB.");
        using var content = new MemoryStream(buffer, 0, length);
        using var reader = XmlReader.Create(content, new XmlReaderSettings
        {
            Async = true, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 65536
        });
        var document = await XDocument.LoadAsync(reader, LoadOptions.None, cancellationToken);
        var body = document.Root?.Name == Soap + "Envelope" ? document.Root.Element(Soap + "Body") : null;
        var result = body?.Element(Api + "GetUserCreditResponse")?.Element(Api + "GetUserCreditResult")?.Value;
        if (body?.Element(Soap + "Fault") is not null ||
            !decimal.TryParse(result, NumberStyles.Float, CultureInfo.InvariantCulture, out var credit) || credit < 0)
            throw new InvalidOperationException("MeliPayamakCredit returned an invalid credit response.");

        await EvaluateAsync(credit, settings, publisher, cancellationToken);
    }

    public async Task<CreditEvaluation> EvaluateAsync(decimal credit, IConfiguration settings, NotificationPublisher publisher,
        CancellationToken cancellationToken, string? stateKey = null, DateTimeOffset? at = null, bool isTest = false)
    {
        if (credit < 0) throw new ArgumentException("Credit must be zero or positive.");
        ValidateAlertSettings(settings, isTest);
        var key = stateKey ?? ((IConfigurationSection)settings).Path;
        var now = at ?? time.GetUtcNow();
        var threshold = settings.GetValue<decimal>("Threshold");
        if (credit >= threshold)
        {
            state.Reset(key);
            return new("Healthy", credit, threshold, null, now, null);
        }
        var reminder = settings.GetValue<TimeSpan>("ReminderInterval");
        if (!state.IsDue(key, now, reminder))
            return new("Suppressed", credit, threshold, null, now, state.LastSent(key) + reminder);
        var id = await publisher.PublishAsync(isTest ? "dashboard:MeliPayamakCredit" : Type, "MeliPayamak credit is low",
            FormattableString.Invariant($"Remaining credit: {credit} SMS; threshold: {threshold} SMS."),
            JsonSerializer.SerializeToElement(new { credit, threshold, unit = "SMS" }),
            settings.GetSection("Types").Get<string[]>(), cancellationToken, isTest);
        // A failed enqueue must not silence the next alert.
        state.MarkSent(key, now);
        logger.LogWarning("Low SMS credit alert queued for {Check}: {Credit} SMS, threshold {Threshold} SMS",
            key, credit, threshold);
        return new("Queued", credit, threshold, id, now, now + reminder);
    }
}
