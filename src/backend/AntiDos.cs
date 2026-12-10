using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Dorbit.Monitoring;

// MVC action filter and Minimal API endpoint filter share the same bounded limiter.
public sealed class AntiDos(AntiDosLimiter limiter) : IAsyncActionFilter, IEndpointFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (!await limiter.AllowAsync(context.HttpContext)) { context.Result = new Microsoft.AspNetCore.Mvc.StatusCodeResult(429); return; }
        await next();
    }
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        await limiter.AllowAsync(context.HttpContext) ? await next(context) : Results.StatusCode(429);
}
public sealed class AntiDosLimiter : IDisposable
{
    private readonly PartitionedRateLimiter<HttpContext> limiter;
    private readonly ILogger<AntiDosLimiter> logger;
    public AntiDosLimiter(IConfiguration config, ILogger<AntiDosLimiter> logger)
    {
        this.logger = logger;
        var permitLimit = config.GetValue("Security:AntiDos:PermitLimit", 30);
        var window = config.GetValue("Security:AntiDos:Window", TimeSpan.FromMinutes(1));
        if (permitLimit < 1 || window <= TimeSpan.Zero) throw new InvalidOperationException("Invalid AntiDos limits.");
        limiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        {
            var descriptor = context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
            var endpoint = context.GetEndpoint() as RouteEndpoint;
            // Route pattern bounds cardinality: IDs/query strings cannot evade the action limit.
            var url = endpoint?.RoutePattern.RawText ?? descriptor?.AttributeRouteInfo?.Template ?? "unknown";
            var controller = descriptor?.ControllerName ?? "MinimalApi";
            var action = descriptor?.ActionName ?? context.GetEndpoint()?.DisplayName ?? "unknown";
            var key = string.Join('|', Dashboard.LoginIp(context), url, controller, action, context.Request.Method);
            var sensitive = new[] { "/mfa/", "/contacts/", "/recovery/", "/tokens" }.Any(part => url.Contains(part, StringComparison.OrdinalIgnoreCase));
            return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions { PermitLimit = sensitive ? Math.Min(10, permitLimit) : permitLimit, Window = window, QueueLimit = 0, AutoReplenishment = true });
        });
    }
    public async ValueTask<bool> AllowAsync(HttpContext context)
    {
        using var lease = await limiter.AcquireAsync(context, 1, context.RequestAborted);
        if (lease.IsAcquired) return true;
        context.Response.Headers.RetryAfter = lease.TryGetMetadata(MetadataName.RetryAfter, out var retry) ? Math.Ceiling(retry.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture) : "60";
        logger.LogWarning("AntiDos blocked IP {Ip} for {Method} {Endpoint}", Dashboard.LoginIp(context), context.Request.Method, context.GetEndpoint()?.DisplayName);
        return false;
    }
    public void Dispose() => limiter.Dispose();
}

public static class SecurityStartup
{
    public static void Warn(IConfiguration config, ILogger logger)
    {
        var secret = config["Jwt:SigningKey"];
        if (string.IsNullOrEmpty(secret) || secret.Contains("THIS IS THE PLACE", StringComparison.Ordinal))
            logger.LogWarning("Jwt:SigningKey uses the public default. Replace it with a private random secret of at least 32 bytes before deployment.");
        if (!config.GetSection("ReverseProxy:KnownProxies").GetChildren().Any() && !config.GetSection("ReverseProxy:KnownNetworks").GetChildren().Any())
            logger.LogWarning("ReverseProxy trusted proxies/networks are not configured. Only framework loopback defaults are trusted.");
        foreach (var channel in new[] { "Sms", "Email" })
        {
            var providers = config.GetSection("AccountMessaging:" + channel).GetChildren().ToArray();
            if (!providers.Any(p => p.GetValue("Enabled", false))) logger.LogWarning("No account {Channel} provider is enabled; OTP delivery is unavailable for this channel", channel);
            foreach (var provider in providers.Where(p => p.GetValue("Enabled", false)))
            {
                var required = provider.Key switch { "Melipayamak" => new[] { "Username", "Password", "Templates:otp" }, "Kavenegar" => ["ApiKey", "Templates:otp"], "Smtp" => ["Host", "From"], "SendGrid" => ["ApiKey", "From"], _ => Array.Empty<string>() };
                if (required.Length == 0 || required.Any(k => string.IsNullOrWhiteSpace(provider[k]) || provider[k]!.StartsWith('<')))
                    logger.LogWarning("AccountMessaging {Channel} provider {Provider} configuration is incomplete", channel, provider.Key);
            }
        }
        foreach (var provider in config.GetSection("Providers").GetChildren().Where(p => p.GetValue("Enabled", false)))
            if (provider.GetSection("Settings").AsEnumerable().Any(p => p.Value is { } v && (v.Contains("example.com") || v.Contains('<'))))
                logger.LogWarning("Notification provider {Provider} contains example settings; configure real credentials and destinations", provider["Type"]);
    }
}
