using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dorbit.Monitoring.Tests;

public class AccountMessagingTests
{
    [Fact]
    public async Task SmsFallbackUsesEachProvidersTemplateMap_AndSkipsDisabledProviders()
    {
        var first = new FakeSms("first", true); var second = new FakeSms("second", false); var disabled = new FakeSms("disabled", false);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AccountMessaging:Sms:first:Enabled"] = "true",
            ["AccountMessaging:Sms:first:Priority"] = "1",
            ["AccountMessaging:Sms:first:Templates:otp"] = "123",
            ["AccountMessaging:Sms:second:Enabled"] = "true",
            ["AccountMessaging:Sms:second:Priority"] = "2",
            ["AccountMessaging:Sms:second:Templates:otp"] = "456",
            ["AccountMessaging:Sms:disabled:Enabled"] = "false",
            ["AccountMessaging:Sms:disabled:Templates:otp"] = "789"
        }).Build();
        var messages = new AccountMessaging(config, [first, second, disabled], [], NullLogger<AccountMessaging>.Instance);
        await messages.SendSmsAsync("+989121234567", "otp", ["a", "b"], CancellationToken.None);
        Assert.Equal("123", first.Template); Assert.Equal("456", second.Template); Assert.Null(disabled.Template);
        Assert.Equal(new[] { "a", "b" }, second.Args);
    }
    [Fact]
    public async Task SmsAdaptersSendApprovedTemplates_AndCheckProviderResultNotJustHttpStatus()
    {
        var transport = new Transport { Body = "{\"RetStatus\":1,\"Value\":\"98765\"}" };
        var meli = new MeliPayamakSms(transport);
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Username"] = "user", ["Password"] = "secret", ["ApiKey"] = "key" }).Build();
        await meli.SendAsync(settings, "+98912", "123", ["111", "222"], CancellationToken.None);
        Assert.Contains("bodyId=123", transport.Sent); Assert.Contains("text=111%3B222", transport.Sent);
        transport.Body = "{\"RetStatus\":1,\"Value\":\"-1\"}";
        await Assert.ThrowsAsync<HttpRequestException>(() => meli.SendAsync(settings, "+98912", "123", ["111"], CancellationToken.None));
        transport.Body = "{\"return\":{\"status\":200}}";
        await new KavenegarSms(transport).SendAsync(settings, "+98912", "456", ["111", "222"], CancellationToken.None);
        Assert.Contains("template=456", transport.Sent); Assert.Contains("token2=222", transport.Sent);
    }
    private sealed class FakeSms(string name, bool fail) : ISmsTemplateProvider
    {
        public string Name => name;
        public string? Template;
        public string[]? Args;
        public Task SendAsync(IConfiguration settings, string to, string templateId, string[] args, CancellationToken ct)
        {
            Template = templateId; Args = args;
            return fail ? Task.FromException(new HttpRequestException()) : Task.CompletedTask;
        }
    }
    private sealed class Transport : HttpMessageHandler, IHttpClientFactory
    {
        public string Body = "";
        public string Sent = "";
        public HttpClient CreateClient(string name) => new(this, false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Sent = await request.Content!.ReadAsStringAsync(ct);
            return new(HttpStatusCode.OK) { Content = new StringContent(Body, System.Text.Encoding.UTF8, "application/json") };
        }
    }
}
