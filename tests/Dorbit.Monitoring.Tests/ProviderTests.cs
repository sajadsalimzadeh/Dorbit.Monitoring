using System.Net;
using System.Text.Json;

namespace Dorbit.Monitoring.Tests;

public class ProviderTests
{
    [Fact]
    public void HtmlTemplatesEscapePayloadsWithoutInterpretingInsertedTemplates()
    {
        var notification = RoutingTests.Message("email") with { Title = "<script>alert(1)</script>", Message = "{{title}}", Data = JsonSerializer.SerializeToElement(new { text = "<img>" }) };
        var rendered = NotificationTemplate.RenderHtml("<b>{{title}}</b> {{message}} {{data}}", notification);
        Assert.Contains("<b>&lt;script&gt;", rendered);
        Assert.DoesNotContain("<script>", rendered);
        Assert.DoesNotContain("<img>", rendered);
        Assert.Contains("{{title}}", rendered);
    }
    [Fact]
    public async Task HttpSendsCustomHeadersAndJsonBody_WithStructuredGrafanaDataAndEscapedText()
    {
        var factory = new CaptureHttp();
        var message = RoutingTests.Message("http") with
        {
            Title = "Alert \"one\"\nsecond line", Message = "{{source}}",
            Data = JsonSerializer.SerializeToElement(new { alerts = new[] { new { status = "firing" } } })
        };
        var settings = RoutingTests.Config(new()
        {
            ["Url"] = "https://example.test/ingest", ["Method"] = "PUT", ["Headers:X-Api-Key"] = "secret",
            ["BodyTemplate"] = "{\"title\":\"{{title}}\",\"message\":\"{{message}}\",\"grafana\":\"{{data}}\"}"
        });
        await new HttpNotificationProvider(factory).SendAsync(message, settings, CancellationToken.None);
        Assert.Equal(HttpMethod.Put, factory.Method);
        Assert.Equal("secret", factory.Headers["X-Api-Key"]);
        using var body = JsonDocument.Parse(factory.Body!);
        Assert.Equal(message.Title, body.RootElement.GetProperty("title").GetString());
        Assert.Equal("{{source}}", body.RootElement.GetProperty("message").GetString());
        Assert.Equal("firing", body.RootElement.GetProperty("grafana").GetProperty("alerts")[0].GetProperty("status").GetString());
    }

    [Fact]
    public async Task HttpSupportsPlainTextBody()
    {
        var factory = new CaptureHttp();
        await new HttpNotificationProvider(factory).SendAsync(RoutingTests.Message("http"), RoutingTests.Config(new()
        {
            ["Url"] = "https://example.test/", ["ContentType"] = "text/plain", ["BodyTemplate"] = "{{source}}: {{title}}"
        }), CancellationToken.None);
        Assert.Equal("test: Title", factory.Body);
    }

    [Fact]
    public async Task SlackUsesWebhookAndTemplate_AndFailuresAreReportedToDispatcher()
    {
        var factory = new CaptureHttp();
        var provider = new SlackNotificationProvider(factory);
        var config = RoutingTests.Config(new() { ["WebhookUrl"] = "https://example.test/slack", ["TextTemplate"] = "{{title}}: {{message}}" });
        await provider.SendAsync(RoutingTests.Message("slack"), config, CancellationToken.None);
        using var body = JsonDocument.Parse(factory.Body!);
        Assert.Equal("Title: Message", body.RootElement.GetProperty("text").GetString());
        factory.Status = HttpStatusCode.TooManyRequests;
        await Assert.ThrowsAsync<HttpRequestException>(() => provider.SendAsync(RoutingTests.Message("slack"), config, CancellationToken.None));
    }

    private sealed class CaptureHttp : HttpMessageHandler, IHttpClientFactory
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string? Body { get; private set; }
        public HttpMethod? Method { get; private set; }
        public Dictionary<string, string> Headers { get; } = new();
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Method = request.Method;
            foreach (var header in request.Headers) Headers[header.Key] = string.Join(",", header.Value);
            return new HttpResponseMessage(Status);
        }
    }
}
