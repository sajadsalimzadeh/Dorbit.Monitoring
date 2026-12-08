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
    public JwtTokens(IConfiguration configuration, ApiKeyStore store)
    {
        this.store = store;
        issuer = configuration["Jwt:Issuer"] ?? throw new InvalidOperationException("Jwt:Issuer is required.");
        audience = configuration["Jwt:Audience"] ?? throw new InvalidOperationException("Jwt:Audience is required.");
        var secret = configuration["Jwt:SigningKey"] ?? "";
        if (Encoding.UTF8.GetByteCount(secret) < 32)
            throw new InvalidOperationException("Set Jwt:SigningKey to a random secret of at least 32 bytes (CLI menu option 2).");
        key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
    }
    public string Create(string subject, IEnumerable<string> permissions, TimeSpan lifetime)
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
        var token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(issuer, audience, claims,
            now, now.Add(lifetime), new SigningCredentials(key, SecurityAlgorithms.HmacSha256)));
        store.Add(new(claims.Single(x => x.Type == JwtRegisteredClaimNames.Jti).Value, subject,
            claims.Where(x => x.Type == "permission").Select(x => x.Value).ToArray(), now, now.Add(lifetime), null));
        return token;
    }
    public ClaimsPrincipal Validate(string token)
    {
        var principal = new JwtSecurityTokenHandler { MapInboundClaims = false }
        .ValidateToken(token, new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true, IssuerSigningKey = key,
            ValidateIssuer = true, ValidIssuer = issuer, ValidateAudience = true, ValidAudience = audience,
            ValidateLifetime = true, RequireExpirationTime = true, RequireSignedTokens = true,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256], ClockSkew = TimeSpan.FromSeconds(30)
        }, out _);
        if (!store.IsActive(principal.FindFirst(JwtRegisteredClaimNames.Jti)?.Value))
            throw new SecurityTokenException("API key is revoked or unregistered.");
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
            var principal = tokens.Validate(header[7..].Trim());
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
    public static void Run(IConfiguration configuration)
    {
        while (true)
        {
            Console.WriteLine("\n2. Generate signing key\n0. Exit");
            var choice = Console.ReadLine();
            if (choice is null or "0") return;
            if (choice == "2")
            {
                Console.WriteLine("Save this as Jwt:SigningKey (or environment variable Jwt__SigningKey):");
                Console.WriteLine(Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)));
                continue;
            }
            continue;
        }
    }
}
