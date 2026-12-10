using System.Security.Claims;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Dorbit.Monitoring;

public static class Dashboard
{
    public const string Scheme = "Dashboard";

    public static string LoginIp(HttpContext context)
    {
        var ip = context.Connection.RemoteIpAddress;
        return (ip?.IsIPv4MappedToIPv6 == true ? ip.MapToIPv4() : ip)?.ToString() ?? "local";
    }

    public static IResult LoginBlocked(HttpContext context, int retryAfter)
    {
        context.Response.Headers.RetryAfter = retryAfter.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Results.Json(new { error = "تلاش‌های ناموفق بیش از حد مجاز است. بعداً دوباره تلاش کنید.", retryAfterSeconds = retryAfter }, statusCode: 429);
    }

    public static void AddMonitoringDashboard(this IServiceCollection services)
    {
        services.AddSingleton<QueueMonitor>();
        services.AddSingleton<CheckMonitor>();
        services.AddSingleton<CreditScenarios>();
        services.AddScoped<MeliPayamakCredit>();
        services.AddSingleton<UserStore>();
        services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";
            options.Cookie.Name = "Dorbit.Dashboard.Antiforgery";
            options.Cookie.SameSite = SameSiteMode.Strict;
        });
        services.AddAuthentication().AddCookie(Scheme, options =>
        {
            options.Cookie.Name = "Dorbit.Dashboard.Session";
            options.Cookie.HttpOnly = true;
            options.Cookie.Path = "/api/dashboard";
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            options.ExpireTimeSpan = TimeSpan.FromDays(36500);
            options.SlidingExpiration = false;
            options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; };
            options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = 403; return Task.CompletedTask; };
            options.Events.OnValidatePrincipal = context =>
            {
                var store = context.HttpContext.RequestServices.GetRequiredService<UserStore>();
                if (long.TryParse(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id) &&
                    store.Get(id) is { Enabled: true } user &&
                    context.Principal?.FindFirstValue("dashboard-version") == user.Stamp &&
                    store.ValidateSession(id, context.Principal?.FindFirstValue("session-id"), LoginIp(context.HttpContext), !HttpMethods.IsGet(context.Request.Method)))
                {
                    var principal = DashboardPermissions.Principal(user);
                    ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim("session-id", context.Principal!.FindFirstValue("session-id")!));
                    context.ReplacePrincipal(principal);
                    return Task.CompletedTask;
                }
                context.RejectPrincipal();
                return context.HttpContext.SignOutAsync(Scheme);
            };
        });
        services.AddAuthorization(options =>
        {
            options.AddPolicy("dashboard", policy => policy.AddAuthenticationSchemes(Scheme, "Bearer").RequireAuthenticatedUser().RequireClaim(ClaimTypes.NameIdentifier));
            foreach (var permission in DashboardPermissions.All)
                options.AddPolicy("dashboard:" + permission, policy => policy.AddAuthenticationSchemes(Scheme, "Bearer")
                    .RequireAuthenticatedUser().RequireClaim(ClaimTypes.NameIdentifier).RequireAssertion(context =>
                        !context.User.HasClaim("must-change-password", "True") &&
                        DashboardPermissions.Has(context.User, permission) &&
                        DashboardPermissions.Has(context.User, permission.Split('.')[0] + ".view")));
        });
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy("dashboard-login", context => RateLimitPartition.GetFixedWindowLimiter(
                LoginIp(context), _ => new FixedWindowRateLimiterOptions
                { PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });
    }

    public static void MapMonitoringDashboard(this WebApplication app)
    {
        app.MapFrontend();
        var api = app.MapGroup("/api/dashboard").AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-cache, no-store";
            http.Response.Headers.Pragma = "no-cache";
            var auth = await http.AuthenticateAsync(Scheme);
            var bearer = !auth.Succeeded ? await http.AuthenticateAsync("Bearer") : null;
            http.User = auth.Succeeded ? auth.Principal! : bearer?.Succeeded == true ? bearer.Principal! : new ClaimsPrincipal(new ClaimsIdentity());
            if (!HttpMethods.IsGet(http.Request.Method) && bearer?.Succeeded != true)
            {
                try { await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http); }
                catch (AntiforgeryValidationException) { return Results.BadRequest(new { error = "Invalid CSRF token. Refresh the dashboard." }); }
            }
            var path = http.Request.Path.Value;
            if (http.User.HasClaim("must-change-password", "True") &&
                path is not ("/api/dashboard/session" or "/api/dashboard/login" or "/api/dashboard/logout" or "/api/dashboard/password"))
                return Results.Json(new { error = "ابتدا رمز عبور خود را تغییر دهید.", mustChangePassword = true }, statusCode: 403);
            try { return await next(context); }
            catch (QueueFullException) { return Results.Json(new { error = "Queue is full. Try again after pending messages are processed." }, statusCode: 503); }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            { return Results.BadRequest(new { error = "نام کاربری یا نقش تکراری است یا دادهٔ ارجاع‌شده معتبر نیست." }); }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
            catch (MessageDeliveryException) { return Results.Json(new { error = "ارسال کد ممکن نشد؛ تنظیمات سرویس ارسال را بررسی کنید." }, statusCode: 503); }
        });
        api.MapAccountSecurity();
        api.MapGet("/session", (HttpContext context, IAntiforgery antiforgery) => Results.Ok(new
        {
            authenticated = context.User.Identity?.IsAuthenticated == true,
            username = context.User.Identity?.Name,
            mustChangePassword = context.User.HasClaim("must-change-password", "True"),
            permissions = context.User.FindAll("permission").Select(c => c.Value).ToArray(),
            csrfToken = antiforgery.GetAndStoreTokens(context).RequestToken
        }));
        api.MapPost("/login", async (DashboardLogin request, UserStore store, HttpContext context) =>
        {
            var ip = LoginIp(context);
            var user = store.Authenticate(request.Username, request.Password, ip);
            if (user is not null && (!store.CanAccess(user.Id, ip) || !store.VerifyMfa(user.Id, request.TotpCode)))
            {
                store.LoginFailed(ip);
                user = null;
            }
            if (user is null)
            {
                var retryAfter = store.LoginRetryAfter(ip);
                return retryAfter > 0 ? LoginBlocked(context, retryAfter)
                    : Results.Json(new { error = "نام کاربری یا رمز عبور نادرست است." }, statusCode: 401);
            }
            var principal = DashboardPermissions.Principal(user);
            ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim("session-id", store.CreateSession(user.Id, ip, context.Request.Headers.UserAgent.ToString(), "cookie")));
            await context.SignInAsync(Scheme, principal);
            return Results.Ok(new { authenticated = true, mustChangePassword = user.MustChangePassword });
        }).RequireRateLimiting("dashboard-login");
        api.MapPost("/password", async (ChangePassword request, UserStore store, HttpContext context) =>
        {
            var id = long.Parse(context.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            if (!store.ChangePassword(id, context.User.FindFirstValue("dashboard-version")!, request))
                return Results.BadRequest(new { error = "رمز فعلی نادرست است." });
            await context.SignOutAsync(Scheme);
            return Results.Ok();
        }).RequireAuthorization("dashboard").RequireRateLimiting("dashboard-login");
        api.MapGet("/users", (UserStore store) => Results.Ok(new
        {
            users = store.Users(),
            roles = store.Roles().Select(r => new { r.Id, r.Name })
        })).RequireAuthorization("dashboard:users.view");
        api.MapPost("/users", (SaveUser request, UserStore store, HttpContext context) =>
        {
            store.SaveUser(null, request, long.Parse(context.User.FindFirstValue(ClaimTypes.NameIdentifier)!));
            return Results.Ok();
        }).RequireAuthorization("dashboard:users.manage");
        api.MapPost("/users/{id:long}", (long id, SaveUser request, UserStore store, HttpContext context) =>
        {
            store.SaveUser(id, request, long.Parse(context.User.FindFirstValue(ClaimTypes.NameIdentifier)!));
            return Results.Ok();
        }).RequireAuthorization("dashboard:users.manage");
        api.MapPost("/users/{id:long}/reset-password", (long id, ResetPassword request, UserStore store) =>
        {
            store.ResetPassword(id, request.Password); return Results.Ok();
        }).RequireAuthorization("dashboard:users.manage");
        api.MapGet("/roles", (UserStore store) => Results.Ok(new { roles = store.Roles(), permissions = DashboardPermissions.All }))
            .RequireAuthorization("dashboard:roles.view");
        api.MapPost("/roles", (SaveRole request, UserStore store) =>
        {
            store.SaveRole(null, request); return Results.Ok();
        }).RequireAuthorization("dashboard:roles.manage");
        api.MapPost("/roles/{id:long}", (long id, SaveRole request, UserStore store) =>
        {
            store.SaveRole(id, request); return Results.Ok();
        }).RequireAuthorization("dashboard:roles.manage");
        api.MapPost("/logout", async (HttpContext context) =>
        {
            context.RequestServices.GetRequiredService<UserStore>().RevokeSessions(long.Parse(context.User.FindFirstValue(ClaimTypes.NameIdentifier)!),
                context.User.FindFirstValue("session-id") ?? context.User.FindFirstValue("jti"));
            await context.SignOutAsync(Scheme);
            return Results.Ok();
        }).RequireAuthorization("dashboard");
        api.MapGet("/api-keys", (ApiKeyStore store, UserStore users) => Results.Ok(store.List().Select(key => key with
        {
            Active = key.Active && (key.UserId is null || users.Sessions(key.UserId.Value).Any(s => s.Id == key.Id))
        }))).RequireAuthorization("dashboard:keys.view");
        api.MapPost("/api-keys", (CreateApiKey request, JwtTokens tokens) =>
        {
            if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 200 ||
                request.Days is { } days && (!double.IsFinite(days) || days <= 0 || days > 3650) ||
                request.Permissions is null || request.Permissions.Length == 0 || request.Permissions.Length > 20 ||
                request.Permissions.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 100))
                throw new ArgumentException("Enter a name, permissions and lifetime between 0 and 3650 days.");
            return Results.Ok(new { token = tokens.Create(request.Name.Trim(), request.Permissions, request.Days is { } d ? TimeSpan.FromDays(d) : null) });
        }).RequireAuthorization("dashboard:keys.create");
        api.MapPost("/api-keys/{id}/revoke", (string id, ApiKeyStore store, UserStore users) =>
        {
            var key = store.List().SingleOrDefault(k => k.Id == id);
            if (!store.Revoke(id)) return Results.NotFound();
            if (key?.UserId is { } userId) users.RevokeSessions(userId, id);
            return Results.Ok();
        }).RequireAuthorization("dashboard:keys.revoke");
        api.MapGet("/state", (HttpContext context, QueueMonitor queue, ProviderCatalog catalog, IConfiguration config, CheckMonitor checks) =>
        {
            var page = context.Request.Query["page"].FirstOrDefault() ?? "overview";
            if (page is not ("overview" or "queue" or "services" or "tests") || !DashboardPermissions.Has(context.User, page + ".view"))
                return Results.StatusCode(403);
            var queueState = queue.Snapshot();
            if (!DashboardPermissions.Has(context.User, "queue.view")) queueState = queueState with { Items = [] };
            return Results.Ok(new
            {
                queue = page is "overview" or "queue" or "tests" ? queueState : null,
                providers = page is "overview" or "tests" ? catalog.Providers.Select(x => new { x.Type, x.Enabled, x.Retry.MaxAttempts, x.Retry.Delay, x.Retry.Timeout }) : null,
                checks = page is "services" or "tests" ? config.GetSection("Checks").GetChildren().Select((x, index) => new
                {
                    index,
                    type = x["Type"],
                    enabled = x.GetValue("Enabled", true),
                    interval = x["Interval"],
                    timeout = x["Timeout"],
                    threshold = x["Settings:Threshold"],
                    reminderInterval = x["Settings:ReminderInterval"],
                    types = x.GetSection("Settings:Types").Get<string[]>(),
                    run = checks.Get(x.Path),
                    canSimulate = string.Equals(x["Type"], "MeliPayamakCredit", StringComparison.OrdinalIgnoreCase)
                }) : null,
                grafanaTypes = page == "tests" ? config.GetSection("Ingestion:Grafana:Types").Get<string[]>() : null,
                logging = page == "tests" ? new
                {
                    seqEnabled = config.GetValue("Serilog:Seq:Enabled", false),
                    fileEnabled = config.GetSection("Serilog:WriteTo").GetChildren().Any(x => x["Name"] == "File"),
                    consoleEnabled = config.GetSection("Serilog:WriteTo").GetChildren().Any(x => x["Name"] == "Console")
                } : null
            });
        }).RequireAuthorization("dashboard");
        api.MapPost("/test/log", (DashboardLog request, ILoggerFactory loggerFactory) =>
        {
            if (request.Level is not ("Warning" or "Error" or "LifecycleInformation"))
                throw new ArgumentException("Select Warning, Error or LifecycleInformation.");
            var id = Guid.NewGuid();
            var logger = loggerFactory.CreateLogger(request.Level == "LifecycleInformation"
                ? "Dorbit.Monitoring.Lifecycle" : "Dorbit.Monitoring.DashboardTests");
            var level = request.Level == "Warning" ? LogLevel.Warning : request.Level == "Error" ? LogLevel.Error : LogLevel.Information;
            var enabled = logger.IsEnabled(level);
            logger.Log(level, "Dashboard log test {TestId}", id);
            return Results.Ok(new { id, enabled });
        }).RequireAuthorization("dashboard:tests.log");
        api.MapPost("/test/providers", async (DashboardSend request, NotificationPublisher publisher, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Message) || request.Types is not { Length: > 0 })
                throw new ArgumentException("Title, message and at least one provider are required.");
            var id = await publisher.PublishAsync("dashboard:provider", request.Title, request.Message, request.Data,
                request.Types, ct, isTest: true);
            return Results.Accepted(value: new { id });
        }).RequireAuthorization("dashboard:tests.providers");
        api.MapPost("/test/grafana", async (DashboardGrafana request, NotificationPublisher publisher, IConfiguration config, CancellationToken ct) =>
        {
            var id = await AlertIngestion.Grafana(request.Payload, publisher,
                request.Types ?? config.GetSection("Ingestion:Grafana:Types").Get<string[]>(), ct, isTest: true);
            return Results.Accepted(value: new { id });
        }).RequireAuthorization("dashboard:tests.grafana");
        api.MapPost("/test/credit", async (DashboardCredit request, CreditScenarios scenarios, MeliPayamakCredit check,
            NotificationPublisher publisher, IConfiguration config, CreditAlertState state, TimeProvider clock, CancellationToken ct) =>
        {
            var registration = config.GetSection("Checks").GetChildren().ElementAtOrDefault(request.CheckIndex);
            if (request.CheckIndex < 0 || registration is null ||
                !string.Equals(registration["Type"], "MeliPayamakCredit", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Select a configured MeliPayamakCredit check.");
            if (request.AdvanceMinutes is < 0 or > 525600 || !double.IsFinite(request.AdvanceMinutes))
                throw new ArgumentException("AdvanceMinutes must be between zero and 525600.");
            var scenario = scenarios.Get(registration.Path);
            await scenario.Gate.WaitAsync(ct);
            try
            {
                var key = $"dashboard:{registration.Path}";
                var at = request.Reset || scenario.At is null ? clock.GetUtcNow() : scenario.At.Value;
                at += TimeSpan.FromMinutes(request.AdvanceMinutes);
                if (request.Reset) state.Reset(key);
                var result = await check.EvaluateAsync(request.Credit, registration.GetSection("Settings"), publisher,
                    ct, key, at, isTest: true);
                scenario.At = at;
                return Results.Ok(result);
            }
            catch (InvalidOperationException) { return Results.BadRequest(new { error = "Check threshold, reminder interval and destination configuration." }); }
            finally { scenario.Gate.Release(); }
        }).RequireAuthorization("dashboard:tests.credit");
    }


}

public sealed record CreateApiKey(string Name, string[] Permissions, double? Days = 1);

public sealed class CreditScenarios
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, CreditScenario> scenarios = new();
    public CreditScenario Get(string key) => scenarios.GetOrAdd(key, _ => new());
}
public sealed class CreditScenario
{
    public SemaphoreSlim Gate { get; } = new(1, 1);
    public DateTimeOffset? At { get; set; }
}
public sealed record DashboardLogin(string Username, string Password, string? TotpCode = null);
public sealed record DashboardLog(string Level);
public sealed record DashboardSend(string Title, string Message, string[] Types, JsonElement? Data = null);
public sealed record DashboardGrafana(JsonElement Payload, string[]? Types = null);
public sealed record DashboardCredit(int CheckIndex, decimal Credit, double AdvanceMinutes = 0, bool Reset = false);
