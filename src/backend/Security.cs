using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Dorbit.Monitoring;

public sealed class JwtTokens
{
    private readonly string issuer;
    private readonly string audience;
    private readonly SymmetricSecurityKey key;
    private readonly ApiKeyStore store;
    private readonly UserStore users;
    public JwtTokens(IConfiguration configuration, ApiKeyStore store, UserStore users)
    {
        this.store = store;
        this.users = users;
        issuer = configuration["Jwt:Issuer"] ?? throw new InvalidOperationException("Jwt:Issuer is required.");
        audience = configuration["Jwt:Audience"] ?? throw new InvalidOperationException("Jwt:Audience is required.");
        var secret = configuration["Jwt:SigningKey"] ?? "<THIS IS THE PLACE TO SET JWT SECRET KEY>";
        if (Encoding.UTF8.GetByteCount(secret) < 32)
            throw new InvalidOperationException("Set Jwt:SigningKey to a random secret of at least 32 bytes (CLI menu option 1).");
        key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
    }
    public string Create(string subject, IEnumerable<string> permissions, TimeSpan? lifetime, long? userId = null, string ip = "local", string device = "API")
    {
        if (string.IsNullOrWhiteSpace(subject) || lifetime <= TimeSpan.Zero)
            throw new ArgumentException("Subject and positive lifetime are required.");
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, subject), new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };
        claims.AddRange(permissions.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct()
            .Select(x => new Claim("permission", x)));
        var now = DateTime.UtcNow;
        DateTime? expires = lifetime is { } ttl ? now.Add(ttl) : null;
        if (userId is not null)
        {
            claims.Add(new Claim("user-id", userId.Value.ToString()));
            users.CreateSession(userId.Value, ip, device, "jwt", claims.Single(x => x.Type == JwtRegisteredClaimNames.Jti).Value,
                expires is { } end ? new DateTimeOffset(end) : null);
        }
        var token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(issuer, audience, claims,
            now, expires, new SigningCredentials(key, SecurityAlgorithms.HmacSha256)));
        store.Add(new(claims.Single(x => x.Type == JwtRegisteredClaimNames.Jti).Value, subject,
            claims.Where(x => x.Type == "permission").Select(x => x.Value).ToArray(), now, expires, null, now, userId));
        return token;
    }
    public ClaimsPrincipal Validate(string token, string ip = "local")
    {
        var principal = new JwtSecurityTokenHandler { MapInboundClaims = false }
        .ValidateToken(token, new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = key,
            ValidateIssuer = true,
            ValidIssuer = issuer,
            ValidateAudience = true,
            ValidAudience = audience,
            ValidateLifetime = true,
            RequireExpirationTime = false,
            RequireSignedTokens = true,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ClockSkew = TimeSpan.FromSeconds(30)
        }, out _);
        if (!store.IsActive(principal.FindFirst(JwtRegisteredClaimNames.Jti)?.Value))
            throw new SecurityTokenException("API key is revoked or unregistered.");
        if (long.TryParse(principal.FindFirst("user-id")?.Value, out var userId) &&
            !users.ValidateSession(userId, principal.FindFirst(JwtRegisteredClaimNames.Jti)?.Value, ip))
            throw new SecurityTokenException("Account session expired or access denied.");
        if (principal.HasClaim(c => c.Type == "user-id"))
        {
            var user = users.Get(userId)!;
            var identity = (ClaimsIdentity)principal.Identity!;
            foreach (var claim in identity.FindAll("permission").ToArray()) identity.RemoveClaim(claim);
            identity.AddClaims(user.Permissions.Select(p => new Claim("permission", p)));
            identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()));
            identity.AddClaim(new Claim(ClaimTypes.Name, user.Username));
            identity.AddClaim(new Claim("dashboard-version", user.Stamp));
            identity.AddClaim(new Claim("must-change-password", user.MustChangePassword.ToString()));
        }
        return principal;
    }
}
public sealed class JwtAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger, UrlEncoder encoder, JwtTokens tokens)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(AuthenticateResult.NoResult());
        try
        {
            var principal = tokens.Validate(header[7..].Trim(), Dashboard.LoginIp(Context));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
        }
        catch (Exception ex) when (ex is SecurityTokenException or ArgumentException)
        {
            return Task.FromResult(AuthenticateResult.Fail("Invalid bearer token."));
        }
    }
    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = "Bearer";
        return base.HandleChallengeAsync(properties);
    }
}
public static class TokenCli
{
    public static void Run()
    {
        while (true)
        {
            Console.WriteLine("\n1. Generate signing key\n0. Exit");
            var choice = Console.ReadLine();
            if (choice is null or "0") return;
            if (choice == "1")
            {
                Console.WriteLine("Save this as Jwt:SigningKey (or environment variable Jwt__SigningKey):");
                Console.WriteLine(Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)));
                continue;
            }
        }
    }
}
