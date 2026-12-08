using System.Text.Json;
using Dorbit.Monitoring;
using Microsoft.AspNetCore.Authentication;
using Serilog;

var cli = args.FirstOrDefault()?.Equals("cli", StringComparison.OrdinalIgnoreCase) == true;
var hostArgs = cli ? args.Skip(1).ToArray() : args;
var builder = WebApplication.CreateBuilder(hostArgs);
// Custom JSON overrides environment JSON; external environment/CLI overrides remain last.
builder.Configuration.AddCustomOverrides(hostArgs);
if (cli)
{
    TokenCli.Run(builder.Configuration);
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
builder.Services.AddAuthentication("Bearer")
    .AddScheme<AuthenticationSchemeOptions, JwtAuthenticationHandler>("Bearer", _ => { });
builder.Services.AddAuthorization(options =>
    options.AddPolicy("ingest", policy => policy.RequireAuthenticatedUser().RequireClaim("permission", "ingest")));
builder.Services.AddMonitoringDashboard();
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
_ = app.Services.GetRequiredService<DashboardCredentials>();
_ = app.Services.GetRequiredService<JwtTokens>();
using (var scope = app.Services.CreateScope())
    app.Services.GetRequiredService<ProviderCatalog>().Validate(scope.ServiceProvider.GetServices<INotificationProvider>());
app.UseAuthentication();
app.UseAuthorization();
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
