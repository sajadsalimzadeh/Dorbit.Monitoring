using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;

namespace Dorbit.Monitoring;

public sealed record AccountPolicy(string[] AllowedNetworks, int MaxTokens, double? TokenHours, DateTimeOffset? RoleExpiresAt);
public sealed record ContactInfo(string? Email, bool EmailVerified, string? Mobile, bool MobileVerified, bool MfaEnabled);
public sealed record SessionView(string Id, string Ip, string Device, long CreatedAt, long LastSeen, long? ExpiresAt);
public sealed record LoginBan(string Ip, int FailedAttempts, long ExpiresAt);

public sealed partial class UserStore
{
    private TimeSpan idleTimeout;
    private int defaultMaxTokens;
    private double? defaultTokenHours;
    private int otpSeconds;
    private int otpAttempts;
    private IDataProtector protector = null!;
    private long Now => clock.GetUtcNow().ToUnixTimeSeconds();

    private void InitializeSecurity(IConfiguration config)
    {
        idleTimeout = config.GetValue("Security:IdleTimeout", TimeSpan.FromMinutes(30));
        defaultMaxTokens = config.GetValue("Security:MaxTokens", 5);
        defaultTokenHours = config.GetValue<double?>("Security:TokenHours") ?? 24;
        otpSeconds = config.GetValue("Security:OtpSeconds", 120);
        otpAttempts = config.GetValue("Security:OtpAttempts", 5);
        if (idleTimeout <= TimeSpan.Zero || defaultMaxTokens < 1 || otpSeconds < 1 || otpAttempts < 1)
            throw new InvalidOperationException("Security timeouts and limits must be positive.");
        // The key ring must be persisted and shared when running multiple instances.
        protector = DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(Path.GetDirectoryName(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(connectionString).DataSource)!, "keys")))
            .CreateProtector("Dorbit.AccountSecrets.v1");
        using var db = Open();
        Execute(db, """
            CREATE TABLE IF NOT EXISTS AccountPolicies(UserId INTEGER PRIMARY KEY REFERENCES Users(Id), Networks TEXT NOT NULL DEFAULT '[]', MaxTokens INTEGER NOT NULL, TokenHours REAL, RoleExpiresAt INTEGER);
            CREATE TABLE IF NOT EXISTS Contacts(UserId INTEGER PRIMARY KEY REFERENCES Users(Id), Email TEXT, EmailVerified INTEGER NOT NULL DEFAULT 0, Mobile TEXT, MobileVerified INTEGER NOT NULL DEFAULT 0, MfaSecret TEXT, PendingSecret TEXT, LastTotpStep INTEGER NOT NULL DEFAULT -1);
            CREATE TABLE IF NOT EXISTS Sessions(Id TEXT PRIMARY KEY, UserId INTEGER NOT NULL REFERENCES Users(Id), Stamp TEXT NOT NULL, Ip TEXT NOT NULL, Device TEXT NOT NULL, CreatedAt INTEGER NOT NULL, LastSeen INTEGER NOT NULL, ExpiresAt INTEGER, Kind TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS IX_Sessions_User ON Sessions(UserId);
            CREATE TABLE IF NOT EXISTS OtpChallenges(Id TEXT PRIMARY KEY, UserId INTEGER NOT NULL REFERENCES Users(Id), Purpose TEXT NOT NULL, Destination TEXT NOT NULL, CodeHash TEXT NOT NULL, ExpiresAt INTEGER NOT NULL, Attempts INTEGER NOT NULL DEFAULT 0);
            """);
    }

    public AccountPolicy Policy(long id)
    {
        lock (gate)
        {
            using var db = Open();
            using var cmd = Command(db, "SELECT Networks,MaxTokens,TokenHours,RoleExpiresAt FROM AccountPolicies WHERE UserId=$id", ("$id", id));
            using var r = cmd.ExecuteReader();
            return r.Read() ? new(System.Text.Json.JsonSerializer.Deserialize<string[]>(r.GetString(0))!, r.GetInt32(1), r.IsDBNull(2) ? null : r.GetDouble(2), r.IsDBNull(3) ? null : DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(3)))
                : new([], defaultMaxTokens, defaultTokenHours, null);
        }
    }

    public void SavePolicy(long id, AccountPolicy policy)
    {
        if (policy.AllowedNetworks is null || policy.AllowedNetworks.Length > 100 || policy.AllowedNetworks.Any(n => !IPNetwork.TryParse(n, out _) && !IPAddress.TryParse(n, out _)) ||
            policy.MaxTokens is < 1 or > 1000 || policy.TokenHours is { } hours && (!double.IsFinite(hours) || hours <= 0 || hours > 87600))
            throw new ArgumentException("محدوده IP، تعداد توکن یا عمر توکن معتبر نیست.");
        lock (gate)
        {
            if (Get(id) is null) throw new ArgumentException("کاربر پیدا نشد.");
            using var db = Open();
            Execute(db, "INSERT OR REPLACE INTO AccountPolicies VALUES($id,$net,$max,$hours,$until)", ("$id", id), ("$net", System.Text.Json.JsonSerializer.Serialize(policy.AllowedNetworks)), ("$max", policy.MaxTokens), ("$hours", (object?)policy.TokenHours ?? DBNull.Value), ("$until", (object?)policy.RoleExpiresAt?.ToUnixTimeSeconds() ?? DBNull.Value));
            RevokeSessions(id);
        }
    }

    public bool CanAccess(long id, string ip)
    {
        var user = Get(id);
        var policy = Policy(id);
        if (user is not { Enabled: true } || policy.RoleExpiresAt <= clock.GetUtcNow()) return false;
        if (policy.AllowedNetworks.Length == 0) return true;
        if (!IPAddress.TryParse(ip, out var address)) return false;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return policy.AllowedNetworks.Any(n => IPNetwork.TryParse(n, out var network) ? network.Contains(address) : IPAddress.Parse(n).Equals(address));
    }

    public string CreateSession(long id, string ip, string device, string kind, string? tokenId = null, DateTimeOffset? expires = null)
    {
        lock (gate)
        {
            if (!CanAccess(id, ip)) throw new ArgumentException("دسترسی حساب یا IP مجاز نیست.");
            var user = Get(id)!;
            var policy = Policy(id);
            using var db = Open();
            Execute(db, "DELETE FROM Sessions WHERE LastSeen <= $idle OR ExpiresAt <= $now OR Stamp<>(SELECT Stamp FROM Users WHERE Id=UserId)", ("$idle", Now - (long)idleTimeout.TotalSeconds), ("$now", Now));
            if (kind == "jwt" && Scalar(db, "SELECT COUNT(*) FROM Sessions WHERE UserId=$id AND Kind='jwt'", ("$id", id)) >= policy.MaxTokens)
                throw new ArgumentException("حداکثر تعداد توکن فعال پر شده است؛ ابتدا یک توکن را لغو کنید.");
            var sid = tokenId ?? Guid.NewGuid().ToString("N");
            var until = expires ?? (policy.TokenHours is { } h ? clock.GetUtcNow().AddHours(h) : (DateTimeOffset?)null);
            Execute(db, "INSERT INTO Sessions VALUES($sid,$id,$stamp,$ip,$device,$now,$now,$until,$kind)", ("$sid", sid), ("$id", id), ("$stamp", user.Stamp), ("$ip", ip), ("$device", device[..Math.Min(device.Length, 256)]), ("$now", Now), ("$until", (object?)until?.ToUnixTimeSeconds() ?? DBNull.Value), ("$kind", kind));
            return sid;
        }
    }

    public bool ValidateSession(long id, string? sid, string ip, bool touch = true)
    {
        lock (gate)
        {
            if (sid is null || !CanAccess(id, ip)) return false;
            using var db = Open();
            var active = Scalar(db, "SELECT COUNT(*) FROM Sessions s JOIN Users u ON u.Id=s.UserId WHERE s.Id=$sid AND s.UserId=$id AND s.Stamp=u.Stamp AND s.LastSeen>$idle AND (s.ExpiresAt IS NULL OR s.ExpiresAt>$now)", ("$sid", sid), ("$id", id), ("$idle", Now - (long)idleTimeout.TotalSeconds), ("$now", Now)) == 1;
            if (active && touch) Execute(db, "UPDATE Sessions SET LastSeen=$now WHERE Id=$sid", ("$now", Now), ("$sid", sid));
            return active;
        }
    }

    public SessionView[] Sessions(long id)
    {
        lock (gate)
        {
            if (Get(id) is not { Enabled: true } || Policy(id).RoleExpiresAt <= clock.GetUtcNow()) return [];
            using var db = Open(); using var cmd = Command(db, "SELECT Id,Ip,Device,CreatedAt,LastSeen,ExpiresAt FROM Sessions WHERE UserId=$id AND Stamp=(SELECT Stamp FROM Users WHERE Id=$id) AND LastSeen>$idle AND (ExpiresAt IS NULL OR ExpiresAt>$now) ORDER BY CreatedAt DESC", ("$id", id), ("$idle", Now - (long)idleTimeout.TotalSeconds), ("$now", Now));
            using var r = cmd.ExecuteReader(); var result = new List<SessionView>();
            while (r.Read()) result.Add(new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetInt64(4), r.IsDBNull(5) ? null : r.GetInt64(5)));
            return result.ToArray();
        }
    }
    public void RevokeSessions(long id, string? sid = null)
    {
        lock (gate) { using var db = Open(); Execute(db, "DELETE FROM Sessions WHERE UserId=$id AND ($sid IS NULL OR Id=$sid)", ("$id", id), ("$sid", (object?)sid ?? DBNull.Value)); }
    }
    public LoginBan[] Bans()
    {
        lock (gate)
        {
            using var db = Open(); using var cmd = Command(db, "SELECT Ip,FailedAttempts,ExpiresAt FROM LoginFailures WHERE FailedAttempts >= $max AND ExpiresAt>$now", ("$max", maxLoginFailures), ("$now", Now));
            using var r = cmd.ExecuteReader(); var result = new List<LoginBan>();
            while (r.Read()) result.Add(new(r.GetString(0), r.GetInt32(1), r.GetInt64(2)));
            return result.ToArray();
        }
    }
    public void Unban(string ip) { lock (gate) { using var db = Open(); Execute(db, "DELETE FROM LoginFailures WHERE Ip=$ip", ("$ip", ip)); } }

    public ContactInfo Contacts(long id)
    {
        lock (gate)
        {
            using var db = Open(); using var cmd = Command(db, "SELECT Email,EmailVerified,Mobile,MobileVerified,MfaSecret FROM Contacts WHERE UserId=$id", ("$id", id));
            using var r = cmd.ExecuteReader(); return r.Read() ? new(r.IsDBNull(0) ? null : r.GetString(0), r.GetBoolean(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetBoolean(3), !r.IsDBNull(4)) : new(null, false, null, false, false);
        }
    }
    public string BeginMfa(long id)
    {
        lock (gate)
        {
            if (Contacts(id).MfaEnabled) throw new ArgumentException("ابتدا MFA فعلی را با کد معتبر غیرفعال کنید.");
            var secret = Totp.NewSecret(); using var db = Open();
            Execute(db, "INSERT INTO Contacts(UserId,PendingSecret) VALUES($id,$secret) ON CONFLICT(UserId) DO UPDATE SET PendingSecret=$secret", ("$id", id), ("$secret", protector.Protect(secret)));
            return secret;
        }
    }
    public bool VerifyMfa(long id, string? code, bool activate = false, bool disable = false)
    {
        lock (gate)
        {
            using var db = Open(); using var transaction = db.BeginTransaction();
            using var cmd = Command(db, "SELECT MfaSecret,PendingSecret,LastTotpStep FROM Contacts WHERE UserId=$id", ("$id", id));
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return !activate && !disable;
            var index = activate ? 1 : 0;
            if (r.IsDBNull(index)) return !activate && !disable;
            var secret = protector.Unprotect(r.GetString(index)); var last = r.GetInt64(2); r.Close();
            var step = Totp.Verify(secret, code, clock.GetUtcNow());
            if (step < 0 || step <= last) return false;
            if (activate) Execute(db, "UPDATE Contacts SET MfaSecret=PendingSecret,PendingSecret=NULL,LastTotpStep=$step WHERE UserId=$id", ("$step", step), ("$id", id));
            else if (disable) Execute(db, "UPDATE Contacts SET MfaSecret=NULL,PendingSecret=NULL,LastTotpStep=-1 WHERE UserId=$id", ("$id", id));
            else Execute(db, "UPDATE Contacts SET LastTotpStep=$step WHERE UserId=$id", ("$step", step), ("$id", id));
            transaction.Commit();
            if (activate || disable) RevokeSessions(id);
            return true;
        }
    }

    public (string Id, string Code) NewOtp(long id, string purpose, string destination)
    {
        lock (gate)
        {
            var code = RandomNumberGenerator.GetInt32(1000000).ToString("D6"); var challenge = Guid.NewGuid().ToString("N");
            using var db = Open();
            Execute(db, "DELETE FROM OtpChallenges WHERE ExpiresAt<=$now OR (UserId=$id AND Purpose=$purpose)", ("$now", Now), ("$id", id), ("$purpose", purpose));
            Execute(db, "INSERT INTO OtpChallenges(Id,UserId,Purpose,Destination,CodeHash,ExpiresAt) VALUES($challenge,$id,$purpose,$dest,$hash,$until)", ("$challenge", challenge), ("$id", id), ("$purpose", purpose), ("$dest", destination), ("$hash", HashOtp(challenge, code)), ("$until", Now + otpSeconds));
            return (challenge, code);
        }
    }
    private static string HashOtp(string id, string code) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id + ":" + code)));
    public bool CompleteOtp(string challenge, string code, string purpose, long? userId = null, string? newPassword = null)
    {
        lock (gate)
        {
            if (newPassword is not null) ValidatePassword(newPassword);
            using var db = Open(); using var tx = db.BeginTransaction();
            using var cmd = Command(db, "SELECT UserId,Destination,CodeHash FROM OtpChallenges WHERE Id=$cid AND Purpose=$purpose AND ExpiresAt>$now AND Attempts<$max", ("$cid", challenge), ("$purpose", purpose), ("$now", Now), ("$max", otpAttempts));
            using var r = cmd.ExecuteReader(); if (!r.Read()) return false;
            var id = r.GetInt64(0); var destination = r.GetString(1); var hash = r.GetString(2); r.Close();
            Execute(db, "UPDATE OtpChallenges SET Attempts=Attempts+1 WHERE Id=$cid", ("$cid", challenge));
            if (userId is not null && id != userId || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(HashOtp(challenge, code))))
            {
                tx.Commit();
                return false;
            }
            Execute(db, "DELETE FROM OtpChallenges WHERE Id=$cid", ("$cid", challenge));
            if (purpose is "email" or "mobile")
            {
                var column = purpose == "email" ? "Email" : "Mobile";
                Execute(db, $"INSERT INTO Contacts(UserId,{column},{column}Verified) VALUES($id,$dest,1) ON CONFLICT(UserId) DO UPDATE SET {column}=$dest,{column}Verified=1", ("$id", id), ("$dest", destination));
            }
            else if (purpose == "reset" && newPassword is not null)
                Execute(db, "UPDATE Users SET PasswordHash=$hash,MustChangePassword=0,Stamp=$stamp WHERE Id=$id", ("$hash", hasher.HashPassword("", newPassword)), ("$stamp", Stamp()), ("$id", id));
            else return false;
            tx.Commit(); return true;
        }
    }
    public long? RecoveryUser(string username)
    {
        lock (gate) { using var db = Open(); using var cmd = Command(db, "SELECT Id FROM Users WHERE Username=$name AND Enabled=1", ("$name", username)); return cmd.ExecuteScalar() is long id ? id : null; }
    }
    public void LoginFailed(string ip)
    {
        lock (gate)
        {
            using var db = Open(); Execute(db, "INSERT INTO LoginFailures VALUES($ip,1,$until) ON CONFLICT(Ip) DO UPDATE SET FailedAttempts=CASE WHEN ExpiresAt<=$now THEN 1 ELSE FailedAttempts+1 END, ExpiresAt=$until", ("$ip", ip), ("$now", Now), ("$until", Now + (long)loginBanDuration.TotalSeconds));
        }
    }
}

public static class Totp
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    public static string NewSecret()
    {
        var bits = string.Concat(RandomNumberGenerator.GetBytes(20).Select(b => Convert.ToString(b, 2).PadLeft(8, '0')));
        return string.Concat(Enumerable.Range(0, bits.Length / 5).Select(i => Alphabet[Convert.ToInt32(bits.Substring(i * 5, 5), 2)]));
    }
    public static string Code(string secret, long step)
    {
        var bits = string.Concat(secret.Select(c => Convert.ToString(Alphabet.IndexOf(c), 2).PadLeft(5, '0')));
        var key = Enumerable.Range(0, bits.Length / 8).Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2)).ToArray();
        Span<byte> counter = stackalloc byte[8]; System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(counter, step);
        var hash = HMACSHA1.HashData(key, counter); var offset = hash[^1] & 15;
        return ((System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(offset, 4)) & 0x7fffffff) % 1000000).ToString("D6");
    }
    public static long Verify(string secret, string? code, DateTimeOffset now)
    {
        if (code is null || code.Length != 6 || code.Any(c => c is < '0' or > '9')) return -1;
        var step = now.ToUnixTimeSeconds() / 30;
        for (var delta = -1; delta <= 1; delta++)
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Code(secret, step + delta)), Encoding.ASCII.GetBytes(code))) return step + delta;
        return -1;
    }
}
