using System.Net.Http.Headers;
using System.Text.Json;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Dorbit.Monitoring;

public interface ISmsTemplateProvider
{
    string Name { get; }
    Task SendAsync(IConfiguration settings, string to, string templateId, string[] args, CancellationToken ct);
}
public sealed class MeliPayamakSms(IHttpClientFactory clients) : ISmsTemplateProvider
{
    public string Name => "Melipayamak";
    public async Task SendAsync(IConfiguration settings, string to, string templateId, string[] args, CancellationToken ct)
    {
        if (!int.TryParse(templateId, out var bodyId) || bodyId <= 0) throw new ArgumentException("Invalid Melipayamak template ID.");
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["username"] = settings["Username"] ?? "",
            ["password"] = settings["Password"] ?? "",
            ["to"] = to,
            ["bodyId"] = templateId,
            ["text"] = string.Join(";", args)
        });
        using var response = await clients.CreateClient("account-messaging").PostAsync("https://rest.payamak-panel.com/api/SendSMS/BaseServiceNumber", content, ct);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        if (!result.TryGetProperty("RetStatus", out var status) || status.GetInt32() != 1 ||
            !result.TryGetProperty("Value", out var value) || !long.TryParse(value.ToString(), out var receipt) || receipt <= 0)
            throw new HttpRequestException("Melipayamak rejected template delivery.");
    }
}
public sealed class KavenegarSms(IHttpClientFactory clients) : ISmsTemplateProvider
{
    public string Name => "Kavenegar";
    public async Task SendAsync(IConfiguration settings, string to, string templateId, string[] args, CancellationToken ct)
    {
        if (args.Length is < 1 or > 3) throw new ArgumentException("Kavenegar supports one to three positional tokens in this adapter.");
        var data = new Dictionary<string, string> { ["receptor"] = to, ["template"] = templateId, ["token"] = args[0] };
        for (var i = 1; i < args.Length; i++) data["token" + (i + 1)] = args[i];
        using var content = new FormUrlEncodedContent(data);
        using var response = await clients.CreateClient("account-messaging").PostAsync($"https://api.kavenegar.com/v1/{Uri.EscapeDataString(settings["ApiKey"] ?? "")}/verify/lookup.json", content, ct);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        if (result.GetProperty("return").GetProperty("status").GetInt32() != 200)
            throw new HttpRequestException("Kavenegar rejected template delivery.");
    }
}
public interface IAccountEmailProvider
{
    string Name { get; }
    Task SendAsync(IConfiguration settings, string to, string subject, string text, CancellationToken ct);
}
public sealed class SmtpAccountEmail : IAccountEmailProvider
{
    public string Name => "Smtp";
    public Task SendAsync(IConfiguration settings, string to, string subject, string text, CancellationToken ct)
    {
        var options = settings.Get<EmailProviderOptions>() ?? new();
        return SmtpDelivery.SendAsync(options, [to], subject, text, false, ct);
    }
}
public sealed class SendGridAccountEmail(IHttpClientFactory clients) : IAccountEmailProvider
{
    public string Name => "SendGrid";
    public async Task SendAsync(IConfiguration settings, string to, string subject, string text, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.sendgrid.com/v3/mail/send");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings["ApiKey"]);
        request.Content = JsonContent.Create(new { personalizations = new[] { new { to = new[] { new { email = to } } } }, from = new { email = settings["From"] }, subject, content = new[] { new { type = "text/plain", value = text } } });
        using var response = await clients.CreateClient("account-messaging").SendAsync(request, ct); response.EnsureSuccessStatusCode();
    }
}
public sealed class AccountMessaging(IConfiguration config, IEnumerable<ISmsTemplateProvider> sms, IEnumerable<IAccountEmailProvider> email, ILogger<AccountMessaging> logger)
{
    public async Task SendSmsAsync(string to, string template, string[] args, CancellationToken ct)
    {
        foreach (var registration in config.GetSection("AccountMessaging:Sms").GetChildren().Where(s => s.GetValue("Enabled", false)).OrderBy(s => s.GetValue("Priority", 0)))
        {
            var handler = sms.SingleOrDefault(p => p.Name.Equals(registration.Key, StringComparison.OrdinalIgnoreCase));
            var templateId = registration["Templates:" + template];
            if (handler is null || string.IsNullOrWhiteSpace(templateId)) continue;
            try { await handler.SendAsync(registration, to, templateId, args, ct); return; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { logger.LogWarning("SMS provider {Provider} failed ({ErrorType}); trying next provider", handler.Name, ex.GetType().Name); }
        }
        throw new MessageDeliveryException();
    }
    public async Task SendEmailAsync(string to, string subject, string text, CancellationToken ct)
    {
        foreach (var registration in config.GetSection("AccountMessaging:Email").GetChildren().Where(s => s.GetValue("Enabled", false)).OrderBy(s => s.GetValue("Priority", 0)))
        {
            var handler = email.SingleOrDefault(p => p.Name.Equals(registration.Key, StringComparison.OrdinalIgnoreCase));
            if (handler is null) continue;
            try { await handler.SendAsync(registration, to, subject, text, ct); return; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { logger.LogWarning("Email provider {Provider} failed ({ErrorType}); trying next provider", handler.Name, ex.GetType().Name); }
        }
        throw new MessageDeliveryException();
    }
}
public sealed class MessageDeliveryException : Exception;
