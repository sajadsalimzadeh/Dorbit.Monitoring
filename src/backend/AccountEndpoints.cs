using System.Security.Claims;
using System.Net.Mail;
using System.Text.RegularExpressions;

namespace Dorbit.Monitoring;

public static class AccountEndpoints
{
    private static long UserId(HttpContext c) => long.Parse(c.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    public static void MapAccountSecurity(this RouteGroupBuilder api)
    {
        api.MapGet("/account", (HttpContext c, UserStore users) => Results.Ok(users.Contacts(UserId(c)))).RequireAuthorization("dashboard");
        api.MapGet("/sessions", (HttpContext c, UserStore users) => Results.Ok(users.Sessions(UserId(c)))).RequireAuthorization("dashboard");
        api.MapPost("/activity", () => Results.Ok()).RequireAuthorization("dashboard");
        api.MapPost("/sessions/revoke", (RevokeSession request, HttpContext c, UserStore users) => { users.RevokeSessions(UserId(c), request.Id); return Results.Ok(); }).RequireAuthorization("dashboard");
        api.MapGet("/users/{id:long}/policy", (long id, UserStore users) => Results.Ok(users.Policy(id))).RequireAuthorization("dashboard:users.view");
        api.MapPost("/users/{id:long}/policy", (long id, AccountPolicy request, UserStore users) => { users.SavePolicy(id, request); return Results.Ok(); }).RequireAuthorization("dashboard:users.manage");
        api.MapGet("/login-bans", (UserStore users) => Results.Ok(users.Bans())).RequireAuthorization("dashboard:users.view");
        api.MapPost("/login-bans/release", (ReleaseBan request, UserStore users) => { users.Unban(request.Ip); return Results.Ok(); }).RequireAuthorization("dashboard:users.manage");
        api.MapPost("/mfa/setup", (HttpContext c, UserStore users) =>
        {
            var secret = users.BeginMfa(UserId(c));
            return Results.Ok(new { secret, uri = $"otpauth://totp/Dorbit:{Uri.EscapeDataString(c.User.Identity!.Name!)}?secret={secret}&issuer=Dorbit&algorithm=SHA1&digits=6&period=30" });
        }).RequireAuthorization("dashboard");
        api.MapPost("/mfa/confirm", (CodeRequest request, HttpContext c, UserStore users) => users.VerifyMfa(UserId(c), request.Code, activate: true) ? Results.Ok() : Results.BadRequest(new { error = "کد معتبر نیست." })).RequireAuthorization("dashboard");
        api.MapPost("/mfa/disable", (CodeRequest request, HttpContext c, UserStore users) => users.VerifyMfa(UserId(c), request.Code, disable: true) ? Results.Ok() : Results.BadRequest(new { error = "کد معتبر نیست." })).RequireAuthorization("dashboard");
        api.MapPost("/contacts/request", async (ContactRequest request, HttpContext c, UserStore users, AccountMessaging messages, CancellationToken ct) =>
        {
            if (request.Channel is not ("email" or "mobile") || string.IsNullOrWhiteSpace(request.Destination) || request.Destination.Length > 254 ||
                (request.Channel == "email" ? !MailAddress.TryCreate(request.Destination, out _) : !Regex.IsMatch(request.Destination, @"\A\+[1-9][0-9]{7,14}\z")))
                throw new ArgumentException("ایمیل معتبر یا شماره موبایل با کد کشور وارد کنید.");
            var otp = users.NewOtp(UserId(c), request.Channel, request.Destination);
            await Deliver(messages, request.Channel, request.Destination, otp.Code, ct);
            return Results.Ok(new { challengeId = otp.Id });
        }).RequireAuthorization("dashboard");
        api.MapPost("/contacts/confirm", (ConfirmContact request, HttpContext c, UserStore users) =>
            request.Channel is "email" or "mobile" && users.CompleteOtp(request.ChallengeId, request.Code, request.Channel, UserId(c)) ? Results.Ok() : Results.BadRequest(new { error = "کد معتبر نیست یا منقضی شده است." })).RequireAuthorization("dashboard");
        api.MapPost("/recovery/request", async (RecoveryRequest request, UserStore users, AccountMessaging messages, ILoggerFactory logs, CancellationToken ct) =>
        {
            // Same shape and status for known and unknown accounts; never disclose contacts.
            var challenge = Guid.NewGuid().ToString("N");
            if (request.Channel is "email" or "mobile" && users.RecoveryUser(request.Username) is { } id)
            {
                var contacts = users.Contacts(id);
                var destination = request.Channel == "email" && contacts.EmailVerified ? contacts.Email : request.Channel == "mobile" && contacts.MobileVerified ? contacts.Mobile : null;
                if (destination is not null)
                {
                    var otp = users.NewOtp(id, "reset", destination); challenge = otp.Id;
                    try { await Deliver(messages, request.Channel, destination, otp.Code, ct); }
                    catch (MessageDeliveryException) { logs.CreateLogger("Dorbit.Monitoring.Security").LogWarning("Password recovery delivery unavailable"); }
                }
            }
            return Results.Ok(new { challengeId = challenge });
        }).RequireRateLimiting("dashboard-login");
        api.MapPost("/recovery/confirm", (RecoverPassword request, UserStore users) => users.CompleteOtp(request.ChallengeId, request.Code, "reset", newPassword: request.NewPassword) ? Results.Ok() : Results.BadRequest(new { error = "کد معتبر نیست یا منقضی شده است." }));
        api.MapPost("/tokens", (UserToken request, HttpContext c, UserStore users, JwtTokens tokens) =>
        {
            var id = UserId(c); var user = users.Get(id)!;
            if (!users.VerifyMfa(id, request.TotpCode)) return Results.BadRequest(new { error = "کد دومرحله‌ای معتبر نیست." });
            var hours = users.Policy(id).TokenHours;
            // User tokens carry only the account's current permissions, never caller supplied claims.
            return Results.Ok(new { token = tokens.Create(user.Username, user.Permissions, hours is { } h ? TimeSpan.FromHours(h) : null, id, Dashboard.LoginIp(c), c.Request.Headers.UserAgent.ToString()) });
        }).RequireAuthorization("dashboard");
    }
    private static Task Deliver(AccountMessaging messages, string channel, string destination, string code, CancellationToken ct) => channel == "email"
        ? messages.SendEmailAsync(destination, "Dorbit verification code", $"Your verification code is {code}.", ct)
        : messages.SendSmsAsync(destination, "otp", [code], ct);
}
public sealed record RevokeSession(string? Id);
public sealed record ReleaseBan(string Ip);
public sealed record CodeRequest(string Code);
public sealed record ContactRequest(string Channel, string Destination);
public sealed record ConfirmContact(string Channel, string ChallengeId, string Code);
public sealed record RecoveryRequest(string Username, string Channel);
public sealed record RecoverPassword(string ChallengeId, string Code, string NewPassword);
public sealed record UserToken(string? TotpCode);
