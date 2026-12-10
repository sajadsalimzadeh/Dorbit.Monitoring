using System.Text.Json;
using Dorbit.Monitoring;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.HttpOverrides;
using System.Net;
using Serilog;

var cli = args.FirstOrDefault()?.Equals("cli", StringComparison.OrdinalIgnoreCase) == true;
var hostArgs = cli ? args.Skip(1).ToArray() : args;
var builder = WebApplication.CreateBuilder(hostArgs);
// Custom JSON overrides environment JSON; external environment/CLI overrides remain last.
builder.Configuration.AddCustomOverrides(hostArgs);
if (cli)
{
    TokenCli.Run();
    return;
}
builder.Logging.ClearProviders();
builder.Services.AddSerilog((services, logging) =>
{
    logging.ReadFrom.Configuration(builder.Configuration).ReadFrom.Services(services);
    var seq = builder.Configuration.GetSection("Serilog:Seq");
    if (seq.GetValue("Enabled", false))
        logging.WriteTo.Seq(seq["ServerUrl"] ?? throw new InvalidOperationException("Seq ServerUrl is required."),
            apiKey: seq["ApiKey"]);
}, preserveStaticLogger: true);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<CreditAlertState>();
builder.Services.AddHttpClient("melipayamak", client => client.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<IPeriodicCheck, MeliPayamakCredit>();
builder.Services.AddSingleton<ApiKeyStore>();
builder.Services.AddSingleton<JwtTokens>();
builder.Services.AddSingleton<AntiDosLimiter>();
builder.Services.AddScoped<AntiDos>();
builder.Services.AddHttpClient("account-messaging", client => client.Timeout = TimeSpan.FromSeconds(15))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<ISmsTemplateProvider, MeliPayamakSms>();
builder.Services.AddScoped<ISmsTemplateProvider, KavenegarSms>();
builder.Services.AddScoped<IAccountEmailProvider, SmtpAccountEmail>();
builder.Services.AddScoped<IAccountEmailProvider, SendGridAccountEmail>();
builder.Services.AddScoped<AccountMessaging>();
builder.Services.AddAuthentication("Bearer")
    .AddScheme<AuthenticationSchemeOptions, JwtAuthenticationHandler>("Bearer", _ => { });
builder.Services.AddAuthorization(options =>
    options.AddPolicy("ingest", policy => policy.RequireAuthenticatedUser().RequireClaim("permission", "ingest")));
builder.Services.AddMonitoringDashboard();
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    // Keep the framework's loopback trust defaults; never trust arbitrary forwarded headers.
    foreach (var proxy in builder.Configuration.GetSection("ReverseProxy:KnownProxies").Get<string[]>() ?? [])
        options.KnownProxies.Add(IPAddress.Parse(proxy));
    foreach (var network in builder.Configuration.GetSection("ReverseProxy:KnownNetworks").Get<string[]>() ?? [])
        options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
});
builder.Services.AddCors(options => options.AddPolicy("DashboardFrontend", policy =>
{
    var origins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
    if (origins.Any(origin => !Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
        uri.Scheme is not ("http" or "https") || origin != uri.GetLeftPart(UriPartial.Authority)))
        throw new InvalidOperationException("Cors:AllowedOrigins must contain explicit HTTP/HTTPS origins without paths or trailing slashes.");
    if (origins.Length > 0) policy.WithOrigins(origins).WithMethods("GET", "POST").WithHeaders("Content-Type", "X-CSRF-TOKEN").AllowCredentials();
}));
builder.Services.AddHttpClient("notifications", client => client.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<INotificationProvider, HttpNotificationProvider>();
builder.Services.AddScoped<INotificationProvider, SlackNotificationProvider>();
builder.Services.AddScoped<INotificationProvider, EmailNotificationProvider>();
builder.Services.AddSingleton<ProviderCatalog>();
builder.Services.AddSingleton<INotificationQueue, NotificationQueue>();
builder.Services.AddSingleton<NotificationPublisher>();
builder.Services.AddScoped<NotificationDispatcher>();
builder.Services.AddHostedService<NotificationWorker>();
builder.Services.AddHostedService<PeriodicCheckWorker>();
var app = builder.Build();
SecurityStartup.Warn(builder.Configuration, app.Logger);
_ = app.Services.GetRequiredService<UserStore>();
_ = app.Services.GetRequiredService<JwtTokens>();
using (var scope = app.Services.CreateScope())
    app.Services.GetRequiredService<ProviderCatalog>().Validate(scope.ServiceProvider.GetServices<INotificationProvider>());
app.UseForwardedHeaders();
app.Use(async (context, next) =>
{
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "same-origin";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers.ContentSecurityPolicy = "connect-src " + FrontendHosting.ApiConnectSource(context, app.Environment) + "; default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'; form-action 'self'; object-src 'none'";
    if (context.Request.Path.StartsWithSegments("/api/dashboard"))
    {
        var size = context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
        if (size is { IsReadOnly: false }) size.MaxRequestBodySize = 65536;
        if (context.Request.ContentLength > 65536) { context.Response.StatusCode = 413; return; }
    }
    await next(context);
});
app.UseFrontendFiles();
app.UseRouting();
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api") && context.GetEndpoint() is not null)
    {
        if (!await context.RequestServices.GetRequiredService<AntiDosLimiter>().AllowAsync(context)) { context.Response.StatusCode = 429; return; }
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try { await next(context); }
        finally
        {
            if (!HttpMethods.IsGet(context.Request.Method) || context.Response.StatusCode >= 400)
                app.Logger.LogWarning("Security audit {Method} {Endpoint} IP {Ip} user {User} status {Status} elapsed {ElapsedMs}ms", context.Request.Method,
                    context.GetEndpoint()?.DisplayName, Dashboard.LoginIp(context), context.User.Identity?.Name, context.Response.StatusCode, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        return;
    }
    await next(context);
});
app.UseCors("DashboardFrontend");
app.UseAuthentication();
app.UseAuthorization();
app.Use(async (context, next) =>
{
    if (HttpMethods.IsPost(context.Request.Method) && context.Request.Path == "/api/dashboard/login")
    {
        var retryAfter = context.RequestServices.GetRequiredService<UserStore>().LoginRetryAfter(Dashboard.LoginIp(context));
        if (retryAfter > 0)
        {
            await Dashboard.LoginBlocked(context, retryAfter).ExecuteAsync(context);
            return;
        }
    }
    await next(context);
});
app.UseRateLimiter();
app.MapMonitoringDashboard();
app.MapGet("/health", () => Results.Ok(new { status = "healthy" }));
app.MapPost("/api/alerts", async (AlertRequest request, NotificationPublisher publisher, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Message))
        return Results.BadRequest(new { error = "Title and Message are required." });
    return await Enqueue(publisher, request.Source ?? "api", request.Title, request.Message,
        request.Data, request.Types, ct);
}).RequireAuthorization("ingest");
app.MapPost("/api/alerts/grafana", async (JsonElement payload, NotificationPublisher publisher,
    IConfiguration config, CancellationToken ct) =>
{
    try
    {
        var id = await AlertIngestion.Grafana(payload, publisher,
            config.GetSection("Ingestion:Grafana:Types").Get<string[]>(), ct);
        return Results.Accepted(value: new { id });
    }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
    catch (QueueFullException) { return Results.StatusCode(StatusCodes.Status503ServiceUnavailable); }
}).RequireAuthorization("ingest");
app.Run();

static async Task<IResult> Enqueue(NotificationPublisher publisher, string source, string title,
    string message, JsonElement? data, string[]? types, CancellationToken ct)
{
    try
    {
        var id = await publisher.PublishAsync(source, title, message, data, types, ct);
        return Results.Accepted(value: new { id });
    }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
    catch (QueueFullException) { return Results.StatusCode(StatusCodes.Status503ServiceUnavailable); }
}

public record AlertRequest(string Title, string Message, JsonElement? Data = null,
    string[]? Types = null, string? Source = null);
public partial class Program;
