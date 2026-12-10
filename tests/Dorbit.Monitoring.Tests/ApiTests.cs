using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Threading.Channels;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;

namespace Dorbit.Monitoring.Tests;

public class ApiTests
{
    private const string Secret = "test-only-key-with-more-than-thirty-two-bytes-never-deploy";
    [Fact]
    public async Task RequiresValidTokenAndIngestPermission()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/alerts", new { title = "t", message = "m" })).StatusCode);
        var tokens = factory.Services.GetRequiredService<JwtTokens>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.Create("test", ["read"], TimeSpan.FromHours(1)));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/alerts", new { title = "t", message = "m" })).StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "malformed");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/alerts/grafana", new { alerts = new object[0] })).StatusCode);
        Assert.Empty(factory.Queue.Items);
    }
    [Fact]
    public async Task AcceptsGrafanaAndGenericAlert_PreservesPayload_EnqueuesOncePerRequest()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            factory.Services.GetRequiredService<JwtTokens>().Create("grafana", ["ingest"], TimeSpan.FromHours(1)));
        var grafana = new { status = "firing", commonAnnotations = new { summary = "Low balance" }, alerts = new[] { new { labels = new { server = "node-1" } } } };
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync("/api/alerts/grafana", grafana)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync("/api/alerts",
            new { title = "Custom", message = "Alert", types = new[] { "slack", "http" }, data = new { credit = 10 } })).StatusCode);
        Assert.Equal(2, factory.Queue.Items.Count);
        var first = factory.Queue.Items.ElementAt(0);
        Assert.Equal("grafana", first.Source);
        Assert.Equal("Low balance", first.Message);
        Assert.Equal("node-1", first.Data!.Value.GetProperty("alerts")[0].GetProperty("labels").GetProperty("server").GetString());
        Assert.Equal(["http", "slack", "email"], first.Types);
        Assert.Equal(["slack", "http"], factory.Queue.Items.ElementAt(1).Types);
    }
    [Fact]
    public async Task InvalidInputAndFullQueueReturnExplicitStatus()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            factory.Services.GetRequiredService<JwtTokens>().Create("test", ["ingest"], TimeSpan.FromHours(1)));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/alerts", new { title = "", message = "m" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/alerts", new { title = "t", message = "m", types = new[] { "unknown" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/alerts/grafana", new[] { 1 })).StatusCode);
        factory.Queue.Full = true;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.PostAsJsonAsync("/api/alerts", new { title = "t", message = "m" })).StatusCode);
    }
    [Theory]
    [InlineData("issuer")]
    [InlineData("audience")]
    [InlineData("signature")]
    [InlineData("expired")]
    public async Task RejectsInvalidJwt(string invalidPart)
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var now = DateTime.UtcNow;
        var token = new JwtSecurityToken(invalidPart == "issuer" ? "wrong" : "test-issuer",
            invalidPart == "audience" ? "wrong" : "test-audience", [new Claim("permission", "ingest")],
            now.AddHours(-2), invalidPart == "expired" ? now.AddHours(-1) : now.AddHours(1),
            new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(invalidPart == "signature" ? new string('x', 64) : Secret)), SecurityAlgorithms.HmacSha256));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/alerts", new { title = "t", message = "m" })).StatusCode);
        Assert.Empty(factory.Queue.Items);
    }
    private sealed class ApiFactory : WebApplicationFactory<Program>
    {
        public CaptureQueue Queue { get; } = new();
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Users:StoragePath"] = Path.Combine(Path.GetTempPath(), "dorbit-tests", Guid.NewGuid() + ".db"),
                ["ApiKeys:StoragePath"] = Path.Combine(Path.GetTempPath(), "dorbit-tests", Guid.NewGuid() + ".json"),
                ["Jwt:SigningKey"] = Secret, ["Jwt:Issuer"] = "test-issuer", ["Jwt:Audience"] = "test-audience",
                ["Providers:0:Enabled"] = "true", ["Providers:1:Enabled"] = "true",
                ["Ingestion:Grafana:Types:0"] = "http", ["Ingestion:Grafana:Types:1"] = "slack"
            }));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<INotificationQueue>();
                services.AddSingleton<INotificationQueue>(Queue);
            });
        }
    }
    internal sealed class CaptureQueue : INotificationQueue
    {
        private readonly Channel<Notification> idle = Channel.CreateUnbounded<Notification>();
        public ConcurrentQueue<Notification> Items { get; } = new();
        public bool Full { get; set; }
        public bool TryEnqueue(Notification notification)
        {
            if (Full) return false;
            Items.Enqueue(notification);
            return true;
        }
        public IAsyncEnumerable<Notification> ReadAllAsync(CancellationToken cancellationToken) => idle.Reader.ReadAllAsync(cancellationToken);
    }
}
