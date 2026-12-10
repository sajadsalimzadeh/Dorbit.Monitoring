using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dorbit.Monitoring;

public static class FrontendHosting
{
    public static string WebRoot(IWebHostEnvironment environment) =>
        environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot");

    public static void UseFrontendFiles(this WebApplication app)
    {
        app.UseStaticFiles(new StaticFileOptions
        {
            RequestPath = "/dashboard",
            OnPrepareResponse = context =>
            {
                context.Context.Response.Headers.CacheControl = context.File.Name.EndsWith(".appsettings.json", StringComparison.OrdinalIgnoreCase)
                    ? "no-store" : "no-cache";
            }
        });
    }

    public static void MapFrontend(this WebApplication app)
    {
        app.MapGet("/", () => Results.Redirect("/dashboard"));
        IResult Index()
        {
            var path = Path.Combine(WebRoot(app.Environment), "index.html");
            return File.Exists(path) ? Results.File(path, "text/html; charset=utf-8") : Results.NotFound();
        }
        app.MapGet("/dashboard", (HttpContext context) => { context.Response.Headers.CacheControl = "no-store"; return Index(); });
        app.MapGet("/dashboard/{**path}", (string? path, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return path?.StartsWith("assets/", StringComparison.OrdinalIgnoreCase) == true || Path.HasExtension(path)
                ? Results.NotFound() : Index();
        });
    }

    // Keep connect-src restricted to the API configured for this hostname when serving the SPA.
    public static string ApiConnectSource(HttpContext context, IWebHostEnvironment environment)
    {
        string? api = null;
        var host = context.Request.Host.Host.ToLowerInvariant();
        var files = new List<string> { "default.appsettings.json" };
        if (Regex.IsMatch(host, @"\A[a-z0-9._-]+\z")) files.Add(host + ".appsettings.json");
        try
        {
            foreach (var file in files)
            {
                var path = Path.Combine(WebRoot(environment), file);
                if (!File.Exists(path)) continue;
                using var json = JsonDocument.Parse(File.ReadAllText(path));
                if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("ApiBaseUrl", out var value))
                    api = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return "'self'"; }
        if (Uri.TryCreate(api, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" && string.IsNullOrEmpty(url.UserInfo))
            return "'self' " + url.GetLeftPart(UriPartial.Authority);
        return "'self'";
    }
}
