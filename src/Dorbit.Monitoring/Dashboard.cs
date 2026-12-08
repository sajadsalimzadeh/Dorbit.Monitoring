using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Dorbit.Monitoring;

public static class Dashboard
{
    public const string Scheme = "Dashboard";

    public static void AddMonitoringDashboard(this IServiceCollection services)
    {
        services.AddSingleton<QueueMonitor>();
        services.AddSingleton<CheckMonitor>();
        services.AddSingleton<CreditScenarios>();
        services.AddScoped<MeliPayamakCredit>();
        services.AddSingleton<DashboardCredentials>();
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
            options.ExpireTimeSpan = TimeSpan.FromHours(8);
            options.SlidingExpiration = false;
            options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; };
            options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = 403; return Task.CompletedTask; };
            options.Events.OnValidatePrincipal = context =>
            {
                var credentials = context.HttpContext.RequestServices.GetRequiredService<DashboardCredentials>();
                if (credentials.IsConfigured && context.Principal?.Identity?.Name == credentials.Username &&
                    context.Principal.FindFirst("dashboard-version")?.Value == credentials.Version)
                    return Task.CompletedTask;
                context.RejectPrincipal();
                return context.HttpContext.SignOutAsync(Scheme);
            };
        });
        services.AddAuthorization(options => options.AddPolicy("dashboard", policy =>
            policy.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser()));
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy("dashboard-login", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new FixedWindowRateLimiterOptions
                { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });
    }

    public static void MapMonitoringDashboard(this WebApplication app)
    {
        app.MapGet("/", () => Results.Redirect("/dashboard"));
        app.MapGet("/dashboard", (HttpContext context) => Asset(context, "index.html", "text/html; charset=utf-8"));
        app.MapGet("/dashboard/assets/{file}", (string file, HttpContext context) => file switch
        {
            "dashboard.css" => Asset(context, file, "text/css; charset=utf-8"),
            "dashboard.js" => Asset(context, file, "text/javascript; charset=utf-8"),
            "Vazirmatn.woff2" => Asset(context, file, "font/woff2"),
            _ => Results.NotFound()
        });
        var api = app.MapGroup("/api/dashboard").AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-cache, no-store";
            http.Response.Headers.Pragma = "no-cache";
            var auth = await http.AuthenticateAsync(Scheme);
            if (auth.Succeeded) http.User = auth.Principal!;
            if (!HttpMethods.IsGet(http.Request.Method))
            {
                try { await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http); }
                catch (AntiforgeryValidationException) { return Results.BadRequest(new { error = "Invalid CSRF token. Refresh the dashboard." }); }
            }
            try { return await next(context); }
            catch (QueueFullException) { return Results.Json(new { error = "Queue is full. Try again after pending messages are processed." }, statusCode: 503); }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
        });
        api.MapGet("/session", (HttpContext context, IAntiforgery antiforgery) => Results.Ok(new
        {
            authenticated = context.User.Identity?.IsAuthenticated == true && context.User.Identity.AuthenticationType == Scheme,
            username = context.User.Identity?.AuthenticationType == Scheme ? context.User.Identity.Name : null,
            csrfToken = antiforgery.GetAndStoreTokens(context).RequestToken
        }));
        api.MapPost("/login", async (DashboardLogin request, DashboardCredentials credentials, HttpContext context) =>
        {
            if (!credentials.IsConfigured)
                return Results.Json(new { error = "رمز داشبورد را در Dashboard:Password تنظیم کنید." }, statusCode: 503);
            if (!credentials.Matches(request.Username, request.Password))
                return Results.Json(new { error = "نام کاربری یا رمز عبور نادرست است." }, statusCode: 401);
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, credentials.Username),
                new Claim("dashboard-version", credentials.Version)], Scheme);
            await context.SignInAsync(Scheme, new ClaimsPrincipal(identity));
            return Results.Ok(new { authenticated = true });
        }).RequireRateLimiting("dashboard-login");
        api.MapPost("/logout", async (HttpContext context) =>
        {
            await context.SignOutAsync(Scheme);
            return Results.Ok();
        }).RequireAuthorization("dashboard");
        api.MapGet("/api-keys", (ApiKeyStore store) => Results.Ok(store.List())).RequireAuthorization("dashboard");
        api.MapPost("/api-keys", (CreateApiKey request, JwtTokens tokens) =>
        {
            if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 200 ||
                !double.IsFinite(request.Days) || request.Days <= 0 || request.Days > 3650 ||
                request.Permissions is null || request.Permissions.Length == 0 || request.Permissions.Length > 20 ||
                request.Permissions.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 100))
                throw new ArgumentException("Enter a name, permissions and lifetime between 0 and 3650 days.");
            return Results.Ok(new { token = tokens.Create(request.Name.Trim(), request.Permissions, TimeSpan.FromDays(request.Days)) });
        }).RequireAuthorization("dashboard");
        api.MapPost("/api-keys/{id}/revoke", (string id, ApiKeyStore store) =>
            store.Revoke(id) ? Results.Ok() : Results.NotFound()).RequireAuthorization("dashboard");
        api.MapGet("/state", (QueueMonitor queue, ProviderCatalog catalog, IConfiguration config, CheckMonitor checks) => Results.Ok(new
        {
            queue = queue.Snapshot(),
            providers = catalog.Providers.Select(x => new { x.Type, x.Enabled, x.Retry.MaxAttempts, x.Retry.Delay, x.Retry.Timeout }),
            checks = config.GetSection("Checks").GetChildren().Select((x, index) => new
            {
                index, type = x["Type"], enabled = x.GetValue("Enabled", true), interval = x["Interval"], timeout = x["Timeout"],
                threshold = x["Settings:Threshold"], reminderInterval = x["Settings:ReminderInterval"],
                types = x.GetSection("Settings:Types").Get<string[]>(), run = checks.Get(x.Path),
                canSimulate = string.Equals(x["Type"], "MeliPayamakCredit", StringComparison.OrdinalIgnoreCase)
            }),
            grafanaTypes = config.GetSection("Ingestion:Grafana:Types").Get<string[]>(),
            logging = new
            {
                seqEnabled = config.GetValue("Serilog:Seq:Enabled", false),
                fileEnabled = config.GetSection("Serilog:WriteTo").GetChildren().Any(x => x["Name"] == "File"),
                consoleEnabled = config.GetSection("Serilog:WriteTo").GetChildren().Any(x => x["Name"] == "Console")
            }
        })).RequireAuthorization("dashboard");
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
        }).RequireAuthorization("dashboard");
        api.MapPost("/test/providers", async (DashboardSend request, NotificationPublisher publisher, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Message) || request.Types is not { Length: > 0 })
                throw new ArgumentException("Title, message and at least one provider are required.");
            var id = await publisher.PublishAsync("dashboard:provider", request.Title, request.Message, request.Data,
                request.Types, ct, isTest: true);
            return Results.Accepted(value: new { id });
        }).RequireAuthorization("dashboard");
        api.MapPost("/test/grafana", async (DashboardGrafana request, NotificationPublisher publisher, IConfiguration config, CancellationToken ct) =>
        {
            var id = await AlertIngestion.Grafana(request.Payload, publisher,
                request.Types ?? config.GetSection("Ingestion:Grafana:Types").Get<string[]>(), ct, isTest: true);
            return Results.Accepted(value: new { id });
        }).RequireAuthorization("dashboard");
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
        }).RequireAuthorization("dashboard");
    }

    private static IResult Asset(HttpContext context, string file, string contentType)
    {
        context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        context.Response.Headers.CacheControl = "no-store";
        var stream = typeof(Dashboard).Assembly.GetManifestResourceStream($"Dorbit.Monitoring.Dashboard.{file}");
        return stream is null ? Results.NotFound() : Results.Stream(stream, contentType);
    }
}

public sealed record CreateApiKey(string Name, string[] Permissions, double Days);

public sealed class DashboardCredentials
{
    public string Username { get; }
    public bool IsConfigured { get; }
    public string Version { get; }
    private readonly byte[] usernameHash;
    private readonly byte[] passwordHash;
    public DashboardCredentials(IConfiguration config)
    {
        Username = config["Dashboard:Username"] ?? "";
        var password = config["Dashboard:Password"] ?? "";
        IsConfigured = !string.IsNullOrWhiteSpace(Username) && !string.IsNullOrWhiteSpace(password);
        usernameHash = SHA256.HashData(Encoding.UTF8.GetBytes(Username));
        passwordHash = SHA256.HashData(Encoding.UTF8.GetBytes(password));
        Version = Convert.ToHexString(SHA256.HashData(usernameHash.Concat(passwordHash).ToArray()));
    }
    public bool Matches(string? username, string? password) =>
        IsConfigured & CryptographicOperations.FixedTimeEquals(usernameHash, SHA256.HashData(Encoding.UTF8.GetBytes(username ?? ""))) &
        CryptographicOperations.FixedTimeEquals(passwordHash, SHA256.HashData(Encoding.UTF8.GetBytes(password ?? "")));
}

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
public sealed record DashboardLogin(string Username, string Password);
public sealed record DashboardLog(string Level);
public sealed record DashboardSend(string Title, string Message, string[] Types, JsonElement? Data = null);
public sealed record DashboardGrafana(JsonElement Payload, string[]? Types = null);
public sealed record DashboardCredit(int CheckIndex, decimal Credit, double AdvanceMinutes = 0, bool Reset = false);
