using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Serilog.Core;
using Serilog.Events;

namespace Dorbit.Monitoring.Tests;

public partial class DashboardTests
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
    public async Task LoginRequiresDatabaseCredentials_AndCookieCannotIngestAlerts()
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
    public async Task FirstLoginRequiresPasswordChange_AndFrontendIsServedFromWwwroot()
    {
        await using var factory = new DashboardFactory { BootstrapOnly = true };
        using var client = factory.CreateClient();
        var html = await client.GetStringAsync("/dashboard");
        Assert.Contains("lang=\"fa\"", html);
        var assets = System.Text.RegularExpressions.Regex.Matches(html, @"/dashboard/assets/index-[a-zA-Z0-9_-]+\.(?:js|css)");
        Assert.Equal(2, assets.Count);
        foreach (System.Text.RegularExpressions.Match asset in assets)
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(asset.Value)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/dashboard/Vazirmatn.woff2")).StatusCode);
        foreach (var route in new[] { "login", "password", "overview", "queue", "services", "tests", "keys", "users", "roles" })
            Assert.Equal(html, await client.GetStringAsync("/dashboard/" + route));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/dashboard/assets/missing.js")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/dashboard/assets/nested/missing.js")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/dashboard/assets/secrets.json")).StatusCode);
        await SetCsrf(client);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/dashboard/login",
            new { username = "admin", password = "admin" })).StatusCode);
        await SetCsrf(client);
        var session = await client.GetFromJsonAsync<JsonElement>("/api/dashboard/session");
        Assert.True(session.GetProperty("mustChangePassword").GetBoolean());
        foreach (var route in new[] { "/state", "/api-keys", "/users", "/roles" })
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/dashboard" + route)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/dashboard/test/log", new { level = "Warning" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/dashboard/password", new { currentPassword = "admin", newPassword = "short" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/dashboard/password", new { currentPassword = "wrong", newPassword = DashboardFactory.Password })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/dashboard/password", new { currentPassword = "admin", newPassword = DashboardFactory.Password })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/dashboard/state")).StatusCode);
        await SetCsrf(client);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/dashboard/login", new { username = "admin", password = "admin" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/dashboard/login", new { username = "admin", password = DashboardFactory.Password })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/dashboard/state")).StatusCode);
        var reloaded = new UserStore(factory.Services.GetRequiredService<IConfiguration>(), factory.Services.GetRequiredService<Microsoft.Extensions.Hosting.IHostEnvironment>());
        Assert.False(reloaded.Authenticate("admin", DashboardFactory.Password)!.MustChangePassword);
        Assert.Null(reloaded.Authenticate("admin", "admin"));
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

    [Fact]
    public async Task PageAndOperationPermissionsAreEnforcedByApi_AndRoleChangesApplyToExistingSession()
    {
        await using var factory = new DashboardFactory();
        using var admin = factory.CreateClient();
        await Login(admin);
        var store = factory.Services.GetRequiredService<UserStore>();
        store.SaveRole(null, new("Viewer", ["queue.view"]));
        var role = store.Roles().Single(r => r.Name == "Viewer");
        store.SaveUser(null, new("viewer", role.Id, true, DashboardFactory.Password), 1);
        var user = store.Users().Single(u => u.Username == "viewer");
        Assert.True(store.ChangePassword(user.Id, store.Get(user.Id)!.Stamp, new(DashboardFactory.Password, "viewer-permanent-password")));
        using var viewer = factory.CreateClient();
        await SetCsrf(viewer);
        Assert.Equal(HttpStatusCode.OK, (await viewer.PostAsJsonAsync("/api/dashboard/login", new { username = "viewer", password = "viewer-permanent-password" })).StatusCode);
        await SetCsrf(viewer);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync("/api/dashboard/state?page=queue")).StatusCode);
        foreach (var route in new[] { "/state", "/state?page=services", "/state?page=tests", "/state?page=users", "/api-keys", "/users", "/roles" })
            Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/dashboard" + route)).StatusCode);
        foreach (var route in new[] { "/test/log", "/test/providers", "/test/grafana", "/test/credit", "/api-keys", "/api-keys/id/revoke", "/users", $"/users/{user.Id}", $"/users/{user.Id}/reset-password", "/roles", $"/roles/{role.Id}" })
            Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync("/api/dashboard" + route, new { })).StatusCode);

        // A view permission does not imply the permission to perform an operation.
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/dashboard/roles/{role.Id}", new { name = "Viewer", permissions = new[] { "tests.view", "services.view" } })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/dashboard/state?page=queue")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync("/api/dashboard/state?page=services")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync("/api/dashboard/test/log", new { level = "Warning" })).StatusCode);
        var services = await viewer.GetFromJsonAsync<JsonElement>("/api/dashboard/state?page=services");
        Assert.Equal(JsonValueKind.Null, services.GetProperty("queue").ValueKind);
        Assert.Equal(JsonValueKind.Null, services.GetProperty("providers").ValueKind);

        store.SaveRole(role.Id, new("Viewer", ["tests.view", "tests.log"]));
        Assert.Equal(HttpStatusCode.OK, (await viewer.PostAsJsonAsync("/api/dashboard/test/log", new { level = "Warning" })).StatusCode);
        // Deactivation invalidates the cookie immediately.
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/dashboard/users/{user.Id}", new { username = "viewer", roleId = role.Id, enabled = false })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await viewer.GetAsync("/api/dashboard/state?page=tests")).StatusCode);
    }

    [Fact]
    public async Task ManagementRejectsForgeryAndInvalidInput_AndResetInvalidatesAllSessions()
    {
        await using var factory = new DashboardFactory();
        using var admin = factory.CreateClient();
        await Login(admin);
        var store = factory.Services.GetRequiredService<UserStore>();
        foreach (var route in new[] { "/users", "/users/1", "/users/1/reset-password", "/roles", "/roles/1", "/password" })
        {
            admin.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/dashboard" + route, new { })).StatusCode);
            await SetCsrf(admin);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/dashboard/roles/1", new { name = "Weakened", permissions = Array.Empty<string>() })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/dashboard/roles", new { name = "Invalid", permissions = new[] { "users.manage" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/dashboard/roles", new { name = "Invalid", permissions = new[] { "invented.view" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/dashboard/users/1", new { username = "operator", roleId = 1, enabled = false })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/dashboard/users", new { username = "operator", roleId = 1, enabled = true, password = DashboardFactory.Password })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/dashboard/users", new { username = "<script>alert(1)</script>", roleId = 1, enabled = true, password = DashboardFactory.Password })).StatusCode);
        // User-controlled SQL syntax remains data, including in Unicode role names.
        const string roleName = "ناظر ';DROP TABLE Users;--<img src=x onerror=alert(1)>";
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync("/api/dashboard/roles", new { name = roleName, permissions = new[] { "overview.view" } })).StatusCode);
        Assert.Single(store.Users());
        var role = store.Roles().Single(r => r.Name == roleName);
        // Overview access exposes counters, not message content from the queue page.
        await factory.Services.GetRequiredService<NotificationPublisher>().PublishAsync("test", "private-title", "private-body", null, ["http"], CancellationToken.None);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync("/api/dashboard/users", new { username = "reader", roleId = role.Id, enabled = true, password = DashboardFactory.Password })).StatusCode);
        var user = store.Users().Single(u => u.Username == "reader");
        Assert.True(store.ChangePassword(user.Id, store.Get(user.Id)!.Stamp, new(DashboardFactory.Password, "reader-permanent-password")));
        using var reader = factory.CreateClient();
        await SetCsrf(reader);
        Assert.Equal(HttpStatusCode.OK, (await reader.PostAsJsonAsync("/api/dashboard/login", new { username = "reader", password = "reader-permanent-password" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync("/api/dashboard/state")).StatusCode);
        var overview = await reader.GetFromJsonAsync<JsonElement>("/api/dashboard/state");
        Assert.Empty(overview.GetProperty("queue").GetProperty("items").EnumerateArray());
        Assert.DoesNotContain("private-body", overview.GetRawText());
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/dashboard/users/{user.Id}/reset-password", new { password = "temporary-password-123" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await reader.GetAsync("/api/dashboard/state")).StatusCode);
        await SetCsrf(reader);
        Assert.Equal(HttpStatusCode.Unauthorized, (await reader.PostAsJsonAsync("/api/dashboard/login", new { username = "reader", password = "reader-permanent-password" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.PostAsJsonAsync("/api/dashboard/login", new { username = "reader", password = "temporary-password-123" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/dashboard/state")).StatusCode);
        Assert.True((await reader.GetFromJsonAsync<JsonElement>("/api/dashboard/session")).GetProperty("mustChangePassword").GetBoolean());
        var response = await admin.GetAsync("/api/dashboard/users");
        var json = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("passwordHash", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("stamp", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(DashboardFactory.Password, json);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Fact]
    public async Task PasswordChangeRevokesOtherCookies_AndFailuresDoNotLockAccount()
    {
        await using var factory = new DashboardFactory();
        using var first = factory.CreateClient();
        using var second = factory.CreateClient();
        await Login(first); await Login(second);
        Assert.Equal(HttpStatusCode.OK, (await first.PostAsJsonAsync("/api/dashboard/password", new { currentPassword = DashboardFactory.Password, newPassword = "changed-permanent-password" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync("/api/dashboard/state")).StatusCode);
        var store = factory.Services.GetRequiredService<UserStore>();
        for (var i = 0; i < 10; i++) Assert.Null(store.Authenticate("operator", "wrong"));
        Assert.NotNull(store.Authenticate("operator", "changed-permanent-password", "192.0.2.2"));
        var reloaded = new UserStore(factory.Services.GetRequiredService<IConfiguration>(), factory.Services.GetRequiredService<Microsoft.Extensions.Hosting.IHostEnvironment>());
        Assert.Null(reloaded.Authenticate("operator", "changed-permanent-password"));
        Assert.NotNull(reloaded.Authenticate("operator", "changed-permanent-password", "192.0.2.2"));
        // An administrative reset changes the password without removing the attacker's IP ban.
        reloaded.ResetPassword(1, "reset-unlocks-password");
        Assert.Null(reloaded.Authenticate("operator", "reset-unlocks-password"));
        Assert.True(reloaded.Authenticate("operator", "reset-unlocks-password", "192.0.2.2")!.MustChangePassword);
        Assert.Null(reloaded.Authenticate("admin", "admin"));
    }

    [Fact]
    public async Task LoginBanIsPerIpAcrossUsernames_PersistsAndExpires_WithoutBlockingVictim()
    {
        await using var factory = new DashboardFactory();
        using var attacker = factory.CreateClient();
        using var victim = factory.CreateClient();
        attacker.DefaultRequestHeaders.Add("X-Test-Peer", "192.0.2.1");
        victim.DefaultRequestHeaders.Add("X-Test-Peer", "192.0.2.2");
        await SetCsrf(attacker); await SetCsrf(victim);
        for (var i = 0; i < 10; i++)
        {
            var response = await attacker.PostAsJsonAsync("/api/dashboard/login",
                new { username = i % 2 == 0 ? "operator" : "nonexistent", password = "wrong" });
            Assert.Equal(i == 9 ? HttpStatusCode.TooManyRequests : HttpStatusCode.Unauthorized, response.StatusCode);
        }
        // An untrusted sender cannot escape the ban by spoofing forwarded headers or IPv4-mapped IPv6.
        attacker.DefaultRequestHeaders.Add("X-Forwarded-For", "198.51.100.10");
        attacker.DefaultRequestHeaders.Remove("X-Test-Peer");
        attacker.DefaultRequestHeaders.Add("X-Test-Peer", "::ffff:192.0.2.1");
        var blocked = await attacker.PostAsJsonAsync("/api/dashboard/login",
            new { username = "operator", password = DashboardFactory.Password });
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.Equal(TimeSpan.FromMinutes(30), blocked.Headers.RetryAfter!.Delta);
        await Login(victim);
        var reloaded = new UserStore(factory.Services.GetRequiredService<IConfiguration>(),
            factory.Services.GetRequiredService<Microsoft.Extensions.Hosting.IHostEnvironment>(), factory.Clock);
        Assert.Null(reloaded.Authenticate("operator", DashboardFactory.Password, "192.0.2.1"));
        Assert.NotNull(reloaded.Authenticate("operator", DashboardFactory.Password, "192.0.2.3"));
        factory.Clock.Now += TimeSpan.FromMinutes(30);
        Assert.Equal(HttpStatusCode.OK, (await attacker.PostAsJsonAsync("/api/dashboard/login",
            new { username = "operator", password = DashboardFactory.Password })).StatusCode);
    }

    [Fact]
    public async Task TrustedProxySeparatesForwardedClientIps()
    {
        await using var factory = new DashboardFactory();
        using var attacker = factory.CreateClient();
        using var victim = factory.CreateClient();
        foreach (var client in new[] { attacker, victim }) client.DefaultRequestHeaders.Add("X-Test-Peer", "127.0.0.1");
        attacker.DefaultRequestHeaders.Add("X-Forwarded-For", "192.0.2.10");
        victim.DefaultRequestHeaders.Add("X-Forwarded-For", "192.0.2.11");
        await SetCsrf(attacker); await SetCsrf(victim);
        for (var i = 0; i < 10; i++)
            await attacker.PostAsJsonAsync("/api/dashboard/login", new { username = "operator", password = "wrong" });
        Assert.Equal(HttpStatusCode.TooManyRequests, (await attacker.PostAsJsonAsync("/api/dashboard/login",
            new { username = "operator", password = DashboardFactory.Password })).StatusCode);
        await Login(victim);
    }

    [Fact]
    public async Task ConfiguredBanCountsConcurrentFailures_AndBlockedRequestsDoNotExtendIt()
    {
        await using var factory = new DashboardFactory();
        var config = new ConfigurationBuilder().AddConfiguration(factory.Services.GetRequiredService<IConfiguration>())
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Dashboard:LoginProtection:MaxFailedAttempts"] = "2",
                ["Dashboard:LoginProtection:BanDuration"] = "00:00:30"
            }).Build();
        var store = new UserStore(config, factory.Services.GetRequiredService<Microsoft.Extensions.Hosting.IHostEnvironment>(), factory.Clock);
        await Task.WhenAll(Enumerable.Range(0, 6).Select(i => Task.Run(() =>
            Assert.Null(store.Authenticate("unknown" + i, "wrong", "192.0.2.20")))));
        Assert.Equal(30, store.LoginRetryAfter("192.0.2.20"));
        factory.Clock.Now += TimeSpan.FromSeconds(29);
        Assert.Null(store.Authenticate("operator", DashboardFactory.Password, "192.0.2.20"));
        Assert.Equal(1, store.LoginRetryAfter("192.0.2.20"));
        factory.Clock.Now += TimeSpan.FromSeconds(1);
        Assert.NotNull(store.Authenticate("operator", DashboardFactory.Password, "192.0.2.20"));
    }

    [Fact]
    public async Task BackendRunsWithoutFrontendBuild_AndCorsAllowsOnlyConfiguredOrigins()
    {
        await using var factory = new DashboardFactory { ServeFrontend = false };
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/dashboard/users")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/dashboard/session")).StatusCode);
        using var allowed = new HttpRequestMessage(HttpMethod.Options, "/api/dashboard/login");
        allowed.Headers.Add("Origin", "http://localhost:5173");
        allowed.Headers.Add("Access-Control-Request-Method", "POST");
        allowed.Headers.Add("Access-Control-Request-Headers", "content-type,x-csrf-token");
        var response = await client.SendAsync(allowed);
        Assert.Equal("http://localhost:5173", response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal("true", response.Headers.GetValues("Access-Control-Allow-Credentials").Single());
        using var denied = new HttpRequestMessage(HttpMethod.Options, "/api/dashboard/login");
        denied.Headers.Add("Origin", "https://untrusted.example");
        denied.Headers.Add("Access-Control-Request-Method", "POST");
        Assert.False((await client.SendAsync(denied)).Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task PublicRuntimeSettingsAreUncached_AndCspAllowsOnlyTheConfiguredApiOrigin()
    {
        await using var factory = new DashboardFactory();
        using var client = factory.CreateClient();
        File.WriteAllText(Path.Combine(factory.FrontendRoot, "localhost.appsettings.json"), "{\"ApiBaseUrl\":\"https://api.example.com/gateway\"}");
        var config = await client.GetAsync("/dashboard/localhost.appsettings.json");
        Assert.Equal(HttpStatusCode.OK, config.StatusCode);
        Assert.Contains("no-store", config.Headers.CacheControl!.ToString());
        Assert.Contains("connect-src 'self' https://api.example.com;", (await client.GetAsync("/dashboard/users")).Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/dashboard/missing.example.com.appsettings.json")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/dashboard/appsettings.json")).StatusCode);
        foreach (var invalidSettings in new[] { "not JSON", "[]" })
        {
            File.WriteAllText(Path.Combine(factory.FrontendRoot, "localhost.appsettings.json"), invalidSettings);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/dashboard/session")).StatusCode);
        }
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
        public bool BootstrapOnly { get; init; }
        public string DatabasePath { get; } = Path.Combine(Path.GetTempPath(), "dorbit-tests", Guid.NewGuid() + ".db");
        public bool ServeFrontend { get; init; } = true;
        public string FrontendRoot { get; } = Path.Combine(Path.GetTempPath(), "dorbit-tests", Guid.NewGuid().ToString());
        public TestTransport Transport { get; } = new();
        public CaptureLogs Logs { get; } = new();
        public TestClock Clock { get; } = new();
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            if (ServeFrontend)
            {
                Directory.CreateDirectory(Path.Combine(FrontendRoot, "assets"));
                File.WriteAllText(Path.Combine(FrontendRoot, "index.html"), """
                    <!doctype html><html lang="fa"><head><script type="module" src="/dashboard/assets/index-test.js"></script><link rel="stylesheet" href="/dashboard/assets/index-test.css"></head><body><div id="root"></div></body></html>
                    """);
                File.WriteAllText(Path.Combine(FrontendRoot, "assets", "index-test.js"), "// independent frontend fixture");
                File.WriteAllText(Path.Combine(FrontendRoot, "assets", "index-test.css"), "body{margin:0}");
                File.WriteAllText(Path.Combine(FrontendRoot, "Vazirmatn.woff2"), "font-fixture");
                File.WriteAllText(Path.Combine(FrontendRoot, "default.appsettings.json"), "{\"ApiBaseUrl\":\"\"}");
            }
            builder.UseWebRoot(FrontendRoot);
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ApiKeys:StoragePath"] = Path.Combine(Path.GetTempPath(), "dorbit-tests", Guid.NewGuid() + ".json"),
                ["Users:StoragePath"] = DatabasePath,
                ["Jwt:SigningKey"] = "test-signing-key-only-not-for-deployment-123456789",
                ["Dashboard:Username"] = "ignored", ["Dashboard:Password"] = "ignored",
                ["Providers:0:Retry:MaxAttempts"] = "2", ["Providers:0:Retry:Delay"] = "00:00:00",
                ["Providers:0:Settings:Url"] = "https://test-http.example/alerts",
                ["Providers:1:Enabled"] = "false", ["Providers:1:Retry:Delay"] = "00:00:00",
                ["Providers:1:Settings:WebhookUrl"] = "https://test-slack.example/webhook",
                ["Providers:2:Retry:Delay"] = "00:00:00", ["Checks:0:Enabled"] = "false",
                ["Checks:0:Settings:Types:0"] = "http", ["Checks:0:Settings:Types:1"] = "slack"
            }));
            builder.ConfigureServices(services =>
            {
                services.AddDataProtection().UseEphemeralDataProtectionProvider();
                services.AddSingleton<IStartupFilter, TestPeerStartupFilter>();
                services.AddSingleton<TimeProvider>(Clock);
                services.AddSingleton<UserStore>(provider =>
                {
                    var store = new UserStore(provider.GetRequiredService<IConfiguration>(), provider.GetRequiredService<Microsoft.Extensions.Hosting.IHostEnvironment>(), Clock);
                    if (!BootstrapOnly)
                    {
                        var admin = store.Get(1)!;
                        store.ChangePassword(1, admin.Stamp, new("admin", Password));
                        store.SaveUser(1, new("operator", 1, true, null), 1);
                    }
                    return store;
                });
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
    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class TestPeerStartupFilter : IStartupFilter
    {
        public Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> Configure(Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> next) => app =>
        {
            Microsoft.AspNetCore.Builder.UseExtensions.Use(app, async (context, nextRequest) =>
            {
                if (IPAddress.TryParse(context.Request.Headers["X-Test-Peer"].ToString(), out var peer))
                    context.Connection.RemoteIpAddress = peer;
                await nextRequest(context);
            });
            next(app);
        };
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
