using System.Net;
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dorbit.Monitoring.Tests;

public class MeliPayamakCreditTests
{
    [Fact]
    public async Task SendsCorrectSoapAndRoutesOnlySelectedDestinations()
    {
        using var fixture = new Fixture();
        fixture.Http.Credit = "199.5";
        fixture.Check.Validate(fixture.Settings);
        await fixture.Run();
        var alert = Assert.Single(fixture.Queue.Items);
        Assert.Equal("MeliPayamakCredit", alert.Source);
        Assert.Equal(["email"], alert.Types);
        Assert.Equal(199.5m, alert.Data!.Value.GetProperty("credit").GetDecimal());
        Assert.Equal("SMS", alert.Data.Value.GetProperty("unit").GetString());
        Assert.Equal("\"http://tempuri.org/GetUserCredit\"", fixture.Http.Action);
        Assert.Equal(HttpMethod.Post, fixture.Http.Method);
        Assert.Equal("text/xml", fixture.Http.ContentType);
        XNamespace api = "http://tempuri.org/";
        var request = XDocument.Parse(fixture.Http.Body!);
        Assert.Equal("user<&", request.Descendants(api + "username").Single().Value);
        Assert.Equal("password<&", request.Descendants(api + "password").Single().Value);
        Assert.Equal("target-account", request.Descendants(api + "targetUsername").Single().Value);
    }

    [Theory]
    [InlineData("00:05:00", 5)]
    [InlineData("06:00:00", 360)]
    [InlineData("12:00:00", 720)]
    public async Task AlertsImmediately_RemindsAtConfiguredInterval_AndResetsAfterRecovery(string reminder, int minutes)
    {
        using var fixture = new Fixture();
        fixture.Config["Checks:0:Settings:ReminderInterval"] = reminder;
        await fixture.Run();
        fixture.Clock.Advance(TimeSpan.FromMinutes(minutes) - TimeSpan.FromSeconds(1));
        await fixture.Run();
        Assert.Single(fixture.Queue.Items);
        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        await fixture.Run();
        Assert.Equal(2, fixture.Queue.Items.Count);
        fixture.Http.Credit = "200"; // equality is healthy
        await fixture.Run();
        Assert.Equal(2, fixture.Queue.Items.Count);
        fixture.Http.Credit = "0";
        await fixture.Run();
        Assert.Equal(3, fixture.Queue.Items.Count);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("NaN")]
    [InlineData("not-a-number")]
    public async Task InvalidCreditDoesNotPublishOrConsumeReminder(string credit)
    {
        using var fixture = new Fixture();
        fixture.Http.Credit = credit;
        await Assert.ThrowsAsync<InvalidOperationException>(fixture.Run);
        Assert.Empty(fixture.Queue.Items);
        fixture.Http.Credit = "100";
        await fixture.Run();
        Assert.Single(fixture.Queue.Items);
    }

    [Theory]
    [InlineData("<html>not SOAP</html>")]
    [InlineData("<broken")]
    [InlineData("<soap:Envelope xmlns:soap='http://schemas.xmlsoap.org/soap/envelope/'><soap:Body><soap:Fault><faultstring>secret</faultstring></soap:Fault></soap:Body></soap:Envelope>")]
    public async Task MalformedResponsesAndSoapFaultsNeverProduceLowCreditAlerts(string body)
    {
        using var fixture = new Fixture();
        fixture.Http.ResponseBody = body;
        await Assert.ThrowsAnyAsync<Exception>(fixture.Run);
        Assert.Empty(fixture.Queue.Items);
    }

    [Fact]
    public async Task HttpFailureAndFullQueueDoNotSuppressNextAttempt()
    {
        using var fixture = new Fixture();
        fixture.Http.Status = HttpStatusCode.Unauthorized;
        await Assert.ThrowsAsync<HttpRequestException>(fixture.Run);
        fixture.Http.Status = HttpStatusCode.OK;
        fixture.Queue.Full = true;
        await Assert.ThrowsAsync<QueueFullException>(fixture.Run);
        fixture.Queue.Full = false;
        await fixture.Run();
        Assert.Single(fixture.Queue.Items);
    }

    [Fact]
    public async Task ReminderStateIsIndependentForMultipleRegistrationsOfSameType()
    {
        using var fixture = new Fixture();
        foreach (var item in fixture.Settings.AsEnumerable(makePathsRelative: true).Where(x => x.Value is not null).ToArray())
            fixture.Config[$"Checks:1:Settings:{item.Key}"] = item.Value;
        await fixture.Run();
        await fixture.Check.CheckAsync(fixture.Config.GetSection("Checks:1:Settings"), fixture.Publisher, CancellationToken.None);
        Assert.Equal(2, fixture.Queue.Items.Count);
        await fixture.Run();
        Assert.Equal(2, fixture.Queue.Items.Count);
    }

    [Theory]
    [InlineData("Threshold", "0")]
    [InlineData("ReminderInterval", "00:00:00")]
    [InlineData("Username", "")]
    [InlineData("Password", "")]
    [InlineData("TargetUsername", "")]
    [InlineData("Endpoint", "http://example.test")]
    [InlineData("Types:0", "unknown")]
    public void RejectsInvalidSettings(string key, string value)
    {
        using var fixture = new Fixture();
        fixture.Config[$"Checks:0:Settings:{key}"] = value;
        Assert.Throws<InvalidOperationException>(() => fixture.Check.Validate(fixture.Settings));
    }

    private sealed class Fixture : IDisposable
    {
        public IConfiguration Config { get; } = RoutingTests.Config(new()
        {
            ["Providers:0:Type"] = "email", ["Providers:1:Type"] = "slack",
            ["Checks:0:Settings:Endpoint"] = "https://example.test/Users.asmx",
            ["Checks:0:Settings:Username"] = "user<&", ["Checks:0:Settings:Password"] = "password<&",
            ["Checks:0:Settings:TargetUsername"] = "target-account",
            ["Checks:0:Settings:Threshold"] = "200", ["Checks:0:Settings:ReminderInterval"] = "06:00:00",
            ["Checks:0:Settings:Types:0"] = "email"
        });
        public IConfigurationSection Settings => Config.GetSection("Checks:0:Settings");
        public ApiTests.CaptureQueue Queue { get; } = new();
        public SoapHttp Http { get; } = new();
        public TestClock Clock { get; } = new();
        public CreditAlertState State { get; } = new();
        public NotificationPublisher Publisher => new(Queue, new ProviderCatalog(Config));
        // A new scoped check instance each time must preserve reminder state.
        public MeliPayamakCredit Check => new(Http, State, Clock, new ProviderCatalog(Config), NullLogger<MeliPayamakCredit>.Instance);
        public Task Run() => Check.CheckAsync(Settings, Publisher, CancellationToken.None);
        public void Dispose() => Http.Dispose();
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan amount) => now += amount;
    }

    private sealed class SoapHttp : HttpMessageHandler, IHttpClientFactory
    {
        public string Credit { get; set; } = "100";
        public string? ResponseBody { get; set; }
        public string? Body { get; private set; }
        public string? Action { get; private set; }
        public HttpMethod? Method { get; private set; }
        public string? ContentType { get; private set; }
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Action = request.Headers.GetValues("SOAPAction").Single();
            Method = request.Method;
            ContentType = request.Content.Headers.ContentType?.MediaType;
            return new HttpResponseMessage(Status)
            {
                Content = new StringContent(ResponseBody ?? $"""
                    <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/">
                      <s:Body><GetUserCreditResponse xmlns="http://tempuri.org/">
                        <GetUserCreditResult>{Credit}</GetUserCreditResult>
                      </GetUserCreditResponse></s:Body>
                    </s:Envelope>
                    """, Encoding.UTF8, "text/xml")
            };
        }
    }
}
