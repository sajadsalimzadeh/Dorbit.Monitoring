using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Dorbit.Monitoring;

public sealed class HttpNotificationProvider(IHttpClientFactory clients) : INotificationProvider
{
    public string Type => "http";
    public async Task SendAsync(Notification notification, IConfiguration settings, CancellationToken cancellationToken)
    {
        var options = settings.Get<HttpProviderOptions>() ?? new();
        using var request = new HttpRequestMessage(new HttpMethod(options.Method), options.Url);
        var body = options.BodyTemplate is null
            ? JsonSerializer.Serialize(notification, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            : options.ContentType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
                ? NotificationTemplate.RenderJson(options.BodyTemplate, notification)
                : NotificationTemplate.RenderText(options.BodyTemplate, notification);
        request.Content = new StringContent(body, Encoding.UTF8, options.ContentType);
        foreach (var header in options.Headers)
        {
            if (!request.Headers.TryAddWithoutValidation(header.Key, header.Value))
            {
                request.Content.Headers.Remove(header.Key);
                if (!request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value))
                    throw new InvalidOperationException($"Invalid header '{header.Key}'.");
            }
        }
        using var response = await clients.CreateClient("notifications").SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}
public sealed class HttpProviderOptions
{
    public string Url { get; set; } = "";
    public string Method { get; set; } = "POST";
    public string ContentType { get; set; } = "application/json";
    public Dictionary<string, string> Headers { get; set; } = new();
    public string? BodyTemplate { get; set; }
}
public sealed class SlackNotificationProvider(IHttpClientFactory clients) : INotificationProvider
{
    public string Type => "slack";
    public async Task SendAsync(Notification notification, IConfiguration settings, CancellationToken cancellationToken)
    {
        var url = settings["WebhookUrl"] ?? throw new InvalidOperationException("Slack WebhookUrl is required.");
        var template = settings["TextTemplate"] ?? "{{title}}\n{{message}}";
        using var response = await clients.CreateClient("notifications").PostAsJsonAsync(url,
            new { text = NotificationTemplate.RenderText(template, notification) }, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}
public sealed class EmailNotificationProvider : INotificationProvider
{
    public string Type => "email";
    public Task SendAsync(Notification notification, IConfiguration settings, CancellationToken cancellationToken)
    {
        var options = settings.Get<EmailProviderOptions>() ?? new();
        var body = options.IsHtml ? NotificationTemplate.RenderHtml(options.BodyTemplate, notification)
            : NotificationTemplate.RenderText(options.BodyTemplate, notification);
        return SmtpDelivery.SendAsync(options, options.To, NotificationTemplate.RenderText(options.SubjectTemplate, notification),
            body, options.IsHtml, cancellationToken);
    }
}
public static class SmtpDelivery
{
    public static async Task SendAsync(EmailProviderOptions options, IEnumerable<string> recipients, string subject,
        string body, bool isHtml, CancellationToken ct)
    {
        using var mail = new MimeMessage();
        mail.From.Add(MailboxAddress.Parse(options.From));
        foreach (var address in recipients) mail.To.Add(MailboxAddress.Parse(address));
        mail.Subject = subject;
        mail.Body = new TextPart(isHtml ? "html" : "plain") { Text = body };
        using var client = new SmtpClient();
        await client.ConnectAsync(options.Host, options.Port, options.Security, ct);
        if (!string.IsNullOrEmpty(options.Username))
            await client.AuthenticateAsync(options.Username, options.Password ?? "", ct);
        await client.SendAsync(mail, ct);
        await client.DisconnectAsync(true, ct);
    }
}
public sealed class EmailProviderOptions
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    public SecureSocketOptions Security { get; set; } = SecureSocketOptions.StartTls;
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string From { get; set; } = "";
    public string[] To { get; set; } = [];
    public string SubjectTemplate { get; set; } = "{{title}}";
    public string BodyTemplate { get; set; } = "{{message}}";
    public bool IsHtml { get; set; }
}
public static class NotificationTemplate
{
    public static string RenderHtml(string template, Notification notification) => Render(template, notification, encodeHtml: true);
    public static string RenderText(string template, Notification notification) => Render(template, notification, encodeHtml: false);
    private static string Render(string template, Notification notification, bool encodeHtml)
    {
        var values = new Dictionary<string, string>
        {
            ["title"] = notification.Title,
            ["message"] = notification.Message,
            ["source"] = notification.Source,
            ["id"] = notification.Id.ToString(),
            ["createdAt"] = notification.CreatedAt.ToString("O"),
            ["data"] = notification.Data?.GetRawText() ?? "null"
        };
        // Single pass: inserted alert text is never interpreted as another template.
        return System.Text.RegularExpressions.Regex.Replace(template, @"\{\{(title|message|source|id|createdAt|data)\}\}",
            match => encodeHtml ? System.Net.WebUtility.HtmlEncode(values[match.Groups[1].Value]) : values[match.Groups[1].Value]);
    }
    public static string RenderJson(string template, Notification notification) =>
        Transform(JsonNode.Parse(template), notification)?.ToJsonString() ?? "null";
    private static JsonNode? Transform(JsonNode? node, Notification notification)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out var text))
            return text == "{{data}}" ? JsonNode.Parse(notification.Data?.GetRawText() ?? "null")
                : JsonValue.Create(RenderText(text, notification));
        if (node is JsonObject obj)
            foreach (var key in obj.Select(x => x.Key).ToArray()) obj[key] = Transform(obj[key]?.DeepClone(), notification);
        if (node is JsonArray array)
            for (var i = 0; i < array.Count; i++) array[i] = Transform(array[i]?.DeepClone(), notification);
        return node;
    }
}
