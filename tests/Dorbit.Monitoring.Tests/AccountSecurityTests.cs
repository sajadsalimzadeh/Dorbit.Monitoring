using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Dorbit.Monitoring.Tests;

public partial class DashboardTests
{
    [Fact]
    public async Task AntiDosCannotBeBypassedWithQueryStrings_AndPartitionsByActionAndIp()
    {
        await using var factory = new DashboardFactory(); using var attacker = factory.CreateClient();
        attacker.DefaultRequestHeaders.Add("X-Test-Peer", "192.0.2.111"); await SetCsrf(attacker);
        for (var i = 0; i < 10; i++)
            Assert.Equal(HttpStatusCode.OK, (await attacker.PostAsJsonAsync("/api/dashboard/recovery/request?bypass=" + i, new { username = "absent", channel = "email" })).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await attacker.PostAsJsonAsync("/api/dashboard/recovery/request?bypass=11", new { username = "absent", channel = "email" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await attacker.GetAsync("/api/dashboard/session")).StatusCode);
        using var other = factory.CreateClient(); other.DefaultRequestHeaders.Add("X-Test-Peer", "192.0.2.112"); await SetCsrf(other);
        Assert.Equal(HttpStatusCode.OK, (await other.PostAsJsonAsync("/api/dashboard/recovery/request", new { username = "absent", channel = "email" })).StatusCode);
    }
    [Fact]
    public async Task IdleExpiryIsNotRenewedByPolling_AndRevocationIsPerSession()
    {
        await using var factory = new DashboardFactory();
        using var first = factory.CreateClient(); using var second = factory.CreateClient();
        await Login(first); await Login(second);
        var users = factory.Services.GetRequiredService<UserStore>();
        Assert.Equal(2, users.Sessions(1).Length);
        factory.Clock.Now += TimeSpan.FromMinutes(29);
        Assert.Equal(HttpStatusCode.OK, (await first.GetAsync("/api/dashboard/state")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await second.PostAsJsonAsync("/api/dashboard/activity", new { })).StatusCode);
        factory.Clock.Now += TimeSpan.FromMinutes(1);
        Assert.Equal(HttpStatusCode.Unauthorized, (await first.GetAsync("/api/dashboard/state")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await second.GetAsync("/api/dashboard/state")).StatusCode);
        users.RevokeSessions(1);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync("/api/dashboard/state")).StatusCode);
    }

    [Fact]
    public async Task NetworkPolicySupportsCidrIpv6_AndRoleExpiryRevokesAccess()
    {
        await using var factory = new DashboardFactory();
        var users = factory.Services.GetRequiredService<UserStore>();
        users.SavePolicy(1, new(["192.0.2.0/24", "2001:db8::/32"], 5, 24, factory.Clock.Now.AddDays(1)));
        Assert.True(users.CanAccess(1, "192.0.2.7")); Assert.True(users.CanAccess(1, "2001:db8::123"));
        Assert.False(users.CanAccess(1, "198.51.100.7"));
        var sid = users.CreateSession(1, "2001:db8::1", "test", "jwt");
        factory.Clock.Now += TimeSpan.FromDays(1);
        Assert.False(users.ValidateSession(1, sid, "2001:db8::1"));
        Assert.False(users.CanAccess(1, "192.0.2.7"));
    }

    [Fact]
    public async Task UnlimitedTokensStillExpireWhenIdle_AndTokenLimitIsEnforced()
    {
        await using var factory = new DashboardFactory();
        var users = factory.Services.GetRequiredService<UserStore>();
        users.SavePolicy(1, new([], 1, null, null));
        var sid = users.CreateSession(1, "local", "test", "jwt");
        Assert.Null(Assert.Single(users.Sessions(1)).ExpiresAt);
        Assert.Throws<ArgumentException>(() => users.CreateSession(1, "local", "test", "jwt"));
        factory.Clock.Now += TimeSpan.FromMinutes(30);
        Assert.False(users.ValidateSession(1, sid, "local"));
        Assert.NotEmpty(users.CreateSession(1, "local", "test", "jwt"));
    }

    [Fact]
    public async Task TotpActivationRequiresProof_RejectsReplay_AndSurvivesRestart()
    {
        await using var factory = new DashboardFactory();
        var users = factory.Services.GetRequiredService<UserStore>();
        var secret = users.BeginMfa(1);
        Assert.False(users.VerifyMfa(1, "bad", activate: true));
        var code = Totp.Code(secret, factory.Clock.Now.ToUnixTimeSeconds() / 30);
        Assert.True(users.VerifyMfa(1, code, activate: true));
        Assert.True(users.Contacts(1).MfaEnabled);
        Assert.False(users.VerifyMfa(1, code));
        Assert.Throws<ArgumentException>(() => users.BeginMfa(1));
        factory.Clock.Now += TimeSpan.FromSeconds(30);
        var reloaded = new UserStore(factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>(), factory.Services.GetRequiredService<Microsoft.Extensions.Hosting.IHostEnvironment>(), factory.Clock);
        Assert.True(reloaded.VerifyMfa(1, Totp.Code(secret, factory.Clock.Now.ToUnixTimeSeconds() / 30)));
        // RFC 6238 SHA1 vector at 59 seconds, truncated to six digits.
        Assert.Equal("287082", Totp.Code("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", 1));
    }

    [Fact]
    public async Task OtpIsPurposeBoundSingleUseAndExpires_AndRecoveryRevokesSessions()
    {
        await using var factory = new DashboardFactory();
        var users = factory.Services.GetRequiredService<UserStore>();
        var otp = users.NewOtp(1, "email", "person@example.com");
        Assert.False(users.CompleteOtp(otp.Id, otp.Code, "mobile", 1));
        Assert.True(users.CompleteOtp(otp.Id, otp.Code, "email", 1));
        Assert.False(users.CompleteOtp(otp.Id, otp.Code, "email", 1));
        Assert.True(users.Contacts(1).EmailVerified);
        var expired = users.NewOtp(1, "mobile", "+989121234567");
        factory.Clock.Now += TimeSpan.FromMinutes(2);
        Assert.False(users.CompleteOtp(expired.Id, expired.Code, "mobile", 1));
        var limited = users.NewOtp(1, "email", "new@example.com");
        for (var i = 0; i < 5; i++) Assert.False(users.CompleteOtp(limited.Id, "wrong", "email", 1));
        Assert.False(users.CompleteOtp(limited.Id, limited.Code, "email", 1));
        var sid = users.CreateSession(1, "local", "test", "cookie");
        var recovery = users.NewOtp(1, "reset", "person@example.com");
        Assert.True(users.CompleteOtp(recovery.Id, recovery.Code, "reset", newPassword: "a-new-recovery-password"));
        Assert.False(users.ValidateSession(1, sid, "local"));
        Assert.NotNull(users.Authenticate("operator", "a-new-recovery-password"));
    }

    [Fact]
    public async Task PersonalJwtUsesCurrentPermissions_AndCannotSurviveRevocation()
    {
        await using var factory = new DashboardFactory(); using var cookie = factory.CreateClient();
        await Login(cookie);
        var response = await cookie.PostAsJsonAsync("/api/dashboard/tokens", new { });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var token = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
        using var bearer = factory.CreateClient(new() { HandleCookies = false });
        bearer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.OK, (await bearer.GetAsync("/api/dashboard/users")).StatusCode);
        // Bearer calls do not use ambient browser credentials and do not need a CSRF cookie.
        Assert.Equal(HttpStatusCode.OK, (await bearer.PostAsJsonAsync("/api/dashboard/activity", new { })).StatusCode);
        factory.Services.GetRequiredService<UserStore>().RevokeSessions(1);
        Assert.Equal(HttpStatusCode.Unauthorized, (await bearer.GetAsync("/api/dashboard/users")).StatusCode);
    }
}
