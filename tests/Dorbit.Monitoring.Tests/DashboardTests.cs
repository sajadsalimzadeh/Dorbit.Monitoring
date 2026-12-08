using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Serilog.Core;
using Serilog.Events;

namespace Dorbit.Monitoring.Tests;

public class DashboardTests
{
    [Theory]
    [InlineData("Warning", LogEventLevel.Warning)]
    [InlineData("Error", LogEventLevel.Error)]
    [InlineData("LifecycleInformation", LogEventLevel.Information)]
    public async Task LogTestWritesAnIdentifiableEventThroughConfiguredPipeline(string level, LogEventLevel expected)
    {
        await using var factory = new DashboardFactory();
        using var client = factory.CreateClient();
        await Login(client);
        var response = await client.PostAsJsonAsync("/api/dashboard/test/log", new { level });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var entry = Assert.Single(factory.Logs.Events, x => x.RenderMessage().Contains(id.ToString()));
        Assert.Equal(expected, entry.Level);
        Assert.Equal(0, factory.Services.GetRequiredService<QueueMonitor>().Snapshot().Accepted);
    }

    [Fact]
    public async Task LoginRequiresConfiguredCredentials_AndCookieCannotIngestAlerts()
    {
        await using var factory = new DashboardFactory();
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/dashboard/state")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/dashboard/login",
            new { username = "operator", password = DashboardFactory.Password })).StatusCode);
        await SetCsrf(client);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/dashboard/login",
            new { username = "operator", password = "wrong" })).StatusCode);
        await Login(client);
        var state = await client.GetAsync("/api/dashboard/state");
        Assert.Equal(HttpStatusCode.OK, state.StatusCode);
        var text = await state.Content.ReadAsStringAsync();
        Assert.DoesNotContain(DashboardFactory.Password, text);
        Assert.DoesNotContain("provider-secret", text);
        Assert.DoesNotContain("webhookUrl", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/alerts", new { title = "t", message = "m" })).StatusCode);
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/dashboard/test/providers",
            new { title = "t", message = "m", types = new[] { "http" } })).StatusCode);
        await SetCsrf(client);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/dashboard/logout", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/dashboard/state")).StatusCode);
    }

    [Fact]
    public async Task UnconfiguredPasswordDisablesLogin_AndAssetsAreIncluded()
    {
        await using var factory = new DashboardFactory { Configured = false };
        using var client = factory.CreateClient();
        var html = await client.GetStringAsync("/dashboard");
        Assert.Contains("lang=\"fa\"", html);
        Assert.Contains("/dashboard/assets/dashboard.js", html);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/dashboard/assets/dashboard.js")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/dashboard/assets/dashboard.css")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/dashboard/assets/secrets.json")).StatusCode);
        await SetCsrf(client);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.PostAsJsonAsync("/api/dashboard/login",
            new { username = "operator", password = "" })).StatusCode);
    }

    [Fact]
    public async Task ProviderTestUsesRealProviderPipeline_WithRetryAndDisabledDestination()
    {
        await using var factory = new DashboardFactory();
        factory.Transport.FailHttpOnce = true;
        using var client = factory.CreateClient();
        await Login(client);
        var response = await client.PostAsJsonAsync("/api/dashboard/test/providers", new
        {
            title = "dashboard transport test", message = "a real provider message",
            types = new[] { "http", "slack" }, data = new { test = true }
        });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var item = await WaitForItem(factory, id);
        Assert.True(item.IsTest);
        Assert.Equal("Delivered", item.Status);
        Assert.Equal(["Failed", "Delivered"], item.Deliveries.Single(x => x.Type == "http").Attempts.Select(x => x.Status));
        Assert.Equal("HTTP 503", item.Deliveries.Single(x => x.Type == "http").Attempts[0].Error);
        Assert.Equal("Delivered", item.Deliveries.Single(x => x.Type == "slack").Status);
        Assert.Equal(2, factory.Transport.HttpCalls);
        Assert.Equal(1, factory.Transport.SlackCalls);
        Assert.Contains("a real provider message", factory.Transport.LastBody);
    }

    [Fact]
    public async Task CreditScenariosUseSyntheticCredit_AndIndependentClockWithoutCallingMeliPayamak()
    {
        await using var factory = new DashboardFactory();
        using var client = factory.CreateClient();
        await Login(client);
        async Task<JsonElement> Evaluate(decimal credit, int advance = 0, bool reset = false)
        {
            var response = await client.PostAsJsonAsync("/api/dashboard/test/credit", new { checkIndex = 0, credit, advanceMinutes = advance, reset });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        Assert.Equal("Queued", (await Evaluate(150, reset: true)).GetProperty("status").GetString());
        Assert.Equal("Suppressed", (await Evaluate(150)).GetProperty("status").GetString());
        Assert.Equal("Queued", (await Evaluate(150, advance: 360)).GetProperty("status").GetString());
        Assert.Equal("Healthy", (await Evaluate(300)).GetProperty("status").GetString());
        Assert.Equal("Queued", (await Evaluate(150)).GetProperty("status").GetString());
        var state = factory.Services.GetRequiredService<CreditAlertState>();
        Assert.Null(state.LastSent("Checks:0:Settings"));
        Assert.NotNull(state.LastSent("dashboard:Checks:0"));
        Assert.Equal(0, factory.Transport.MeliCalls);
    }

    [Fact]
    public async Task GrafanaTestSharesParsing_AndFailuresAreVisibleWithoutLeakingSecrets()
    {
        await using var factory = new DashboardFactory();
        using var client = factory.CreateClient();
        await Login(client);
        var response = await client.PostAsJsonAsync("/api/dashboard/test/grafana", new
        {
            payload = new { title = "Grafana test", commonAnnotations = new { summary = "Synthetic incident" } },
            types = new[] { "email", "http" }
        });
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var item = await WaitForItem(factory, id);
        Assert.Equal("PartialFailure", item.Status);
        Assert.Equal("Synthetic incident", item.Message);
        Assert.Equal("dashboard:grafana", item.Source);
        Assert.Equal("Failed", item.Deliveries.Single(x => x.Type == "email").Status);
        Assert.DoesNotContain("provider-secret", JsonSerializer.Serialize(item));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/dashboard/test/grafana",
            new { payload = new[] { 1 } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/dashboard/test/providers",
            new { title = "t", message = "m", types = new[] { "unknown" } })).StatusCode);
    }

    [Fact]
    public async Task ApiKeysRequireLoginAndCsrf_AndRevokePersists()
    {
        await using var factory = new DashboardFactory();
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/dashboard/api-keys")).StatusCode);
        await Login(client);
        var response = await client.PostAsJsonAsync("/api/dashboard/api-keys", new { name = "grafana", permissions = new[] { "ingest" }, days = 1 });
        response.EnsureSuccessStatusCode();
        var created = await response.Content.ReadFromJsonAsync<JsonElement>();
        var token = created.GetProperty("token").GetString()!;
        var tokens = factory.Services.GetRequiredService<JwtTokens>();
        var principal = tokens.Validate(token);
        var id = principal.FindFirst("jti")!.Value;
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"/api/dashboard/api-keys/{id}/revoke", new { })).StatusCode);
        await SetCsrf(client);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync($"/api/dashboard/api-keys/{id}/revoke", new { })).StatusCode);
        Assert.Throws<Microsoft.IdentityModel.Tokens.SecurityTokenException>(() => tokens.Validate(token));
        var store = new ApiKeyStore(factory.Services.GetRequiredService<IConfiguration>(), factory.Services.GetRequiredService<Microsoft.Extensions.Hosting.IHostEnvironment>());
        Assert.False(store.IsActive(id));
        Assert.Contains(store.List(), x => x.Id == id && x.RevokedAt is not null);
        var list = await client.GetStringAsync("/api/dashboard/api-keys");
        Assert.DoesNotContain(token, list);
    }

    private static async Task SetCsrf(HttpClient client)
    {
        var session = await client.GetFromJsonAsync<JsonElement>("/api/dashboard/session");
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", session.GetProperty("csrfToken").GetString());
    }
    private static async Task Login(HttpClient client)
    {
        await SetCsrf(client);
        var response = await client.PostAsJsonAsync("/api/dashboard/login", new { username = "operator", password = DashboardFactory.Password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await SetCsrf(client);
    }
    private static async Task<QueueItemView> WaitForItem(DashboardFactory factory, Guid id)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            var item = factory.Services.GetRequiredService<QueueMonitor>().Snapshot().Items.Single(x => x.Id == id);
            if (item.CompletedAt is not null) return item;
            await Task.Delay(10, timeout.Token);
        }
    }

    private sealed class DashboardFactory : WebApplicationFactory<Program>
    {
        public const string Password = "test-only-password-4A6c9e-not-for-deployment";
        public bool Configured { get; init; } = true;
        public TestTransport Transport { get; } = new();
        public CaptureLogs Logs { get; } = new();
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ApiKeys:StoragePath"] = Path.Combine(Path.GetTempPath(), "dorbit-tests", Guid.NewGuid() + ".json"),
                ["Dashboard:Username"] = "operator", ["Dashboard:Password"] = Configured ? Password : "",
                ["Providers:0:Retry:MaxAttempts"] = "2", ["Providers:0:Retry:Delay"] = "00:00:00",
                ["Providers:0:Settings:Url"] = "https://test-http.example/alerts",
                ["Providers:1:Enabled"] = "false", ["Providers:1:Retry:Delay"] = "00:00:00",
                ["Providers:1:Settings:WebhookUrl"] = "https://test-slack.example/webhook",
                ["Providers:2:Retry:Delay"] = "00:00:00", ["Checks:0:Enabled"] = "false",
                ["Checks:0:Settings:Types:0"] = "http", ["Checks:0:Settings:Types:1"] = "slack"
            }));
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<ILogEventSink>(Logs);
                services.AddHttpClient("notifications").ConfigurePrimaryHttpMessageHandler(() => Transport);
                services.AddHttpClient("melipayamak").ConfigurePrimaryHttpMessageHandler(() => Transport);
                services.RemoveAll<INotificationProvider>();
                services.AddScoped<INotificationProvider, HttpNotificationProvider>();
                services.AddScoped<INotificationProvider, SlackNotificationProvider>();
                services.AddScoped<INotificationProvider>(_ => new FailingEmail());
            });
        }
    }
    private sealed class FailingEmail : INotificationProvider
    {
        public string Type => "email";
        public Task SendAsync(Notification notification, IConfiguration settings, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("provider-secret must never appear in dashboard");
    }
    private sealed class TestTransport : HttpMessageHandler
    {
        public bool FailHttpOnce { get; set; }
        public int HttpCalls, SlackCalls, MeliCalls;
        public string LastBody = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            if (request.RequestUri!.Host == "test-http.example")
            {
                if (Interlocked.Increment(ref HttpCalls) == 1 && FailHttpOnce)
                    return new(HttpStatusCode.ServiceUnavailable);
            }
            else if (request.RequestUri.Host == "test-slack.example") Interlocked.Increment(ref SlackCalls);
            else Interlocked.Increment(ref MeliCalls);
            return new(HttpStatusCode.OK) { Content = new StringContent("ok") };
        }
    }
    private sealed class CaptureLogs : ILogEventSink
    {
        public System.Collections.Concurrent.ConcurrentQueue<LogEvent> Events { get; } = new();
        public void Emit(LogEvent logEvent) => Events.Enqueue(logEvent);
    }
}
