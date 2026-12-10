using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace Dorbit.Monitoring;

public static class DashboardPermissions
{
    public static readonly string[] All = ["overview.view", "queue.view", "services.view", "tests.view",
        "tests.providers", "tests.grafana", "tests.credit", "tests.log", "keys.view", "keys.create", "keys.revoke",
        "users.view", "users.manage", "roles.view", "roles.manage"];

    public static bool Has(ClaimsPrincipal user, string permission) => user.HasClaim("permission", permission);
    public static ClaimsPrincipal Principal(DashboardUser user) => new(new ClaimsIdentity(
        new[] { new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()), new Claim(ClaimTypes.Name, user.Username),
            new Claim("dashboard-version", user.Stamp), new Claim("must-change-password", user.MustChangePassword.ToString()) }
        .Concat(user.Permissions.Select(p => new Claim("permission", p))), Dashboard.Scheme));
}

public sealed record DashboardUser(long Id, string Username, long RoleId, string RoleName, bool Enabled,
    bool MustChangePassword, string Stamp, string[] Permissions);
public sealed record UserView(long Id, string Username, long RoleId, string RoleName, bool Enabled, bool MustChangePassword);
public sealed record RoleView(long Id, string Name, bool IsSystem, string[] Permissions);
public sealed record SaveUser(string Username, long RoleId, bool Enabled, string? Password);
public sealed record SaveRole(string Name, string[] Permissions);
public sealed record ChangePassword(string CurrentPassword, string NewPassword);
public sealed record ResetPassword(string Password);

// SQLite is authoritative for account state, permissions and session revocation on every request.
public sealed partial class UserStore
{
    private readonly string connectionString;
    private readonly object gate = new();
    private readonly PasswordHasher<string> hasher = new(Options.Create(new PasswordHasherOptions { IterationCount = 220_000 }));
    private readonly string dummyHash;
    private readonly int maxLoginFailures;
    private readonly TimeSpan loginBanDuration;
    private readonly TimeProvider clock;
    private static string Stamp() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    public UserStore(IConfiguration config, IHostEnvironment environment, TimeProvider? clock = null)
    {
        this.clock = clock ?? TimeProvider.System;
        maxLoginFailures = config.GetValue("Dashboard:LoginProtection:MaxFailedAttempts", 10);
        loginBanDuration = config.GetValue("Dashboard:LoginProtection:BanDuration", TimeSpan.FromMinutes(30));
        if (maxLoginFailures < 1 || loginBanDuration < TimeSpan.FromSeconds(1) || loginBanDuration > TimeSpan.FromDays(30))
            throw new InvalidOperationException("LoginProtection requires positive MaxFailedAttempts and BanDuration between one second and 30 days.");
        var path = Path.GetFullPath(config["Users:StoragePath"] ?? "data/users.db", environment.ContentRootPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        connectionString = new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true }.ToString();
        dummyHash = hasher.HashPassword("", Stamp());
        using var db = Open();
        using var transaction = db.BeginTransaction();
        Execute(db, """
            CREATE TABLE IF NOT EXISTS Roles (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL COLLATE NOCASE UNIQUE, IsSystem INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS Permissions (Name TEXT PRIMARY KEY);
            CREATE TABLE IF NOT EXISTS RolePermissions (RoleId INTEGER NOT NULL REFERENCES Roles(Id), Permission TEXT NOT NULL REFERENCES Permissions(Name), PRIMARY KEY(RoleId, Permission));
            CREATE TABLE IF NOT EXISTS Users (Id INTEGER PRIMARY KEY, Username TEXT NOT NULL COLLATE NOCASE UNIQUE,
                PasswordHash TEXT NOT NULL, RoleId INTEGER NOT NULL REFERENCES Roles(Id), Enabled INTEGER NOT NULL,
                MustChangePassword INTEGER NOT NULL, Stamp TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS LoginFailures (Ip TEXT PRIMARY KEY, FailedAttempts INTEGER NOT NULL, ExpiresAt INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS IX_LoginFailures_ExpiresAt ON LoginFailures(ExpiresAt);
            """);
        foreach (var permission in DashboardPermissions.All)
            Execute(db, "INSERT OR IGNORE INTO Permissions VALUES ($p)", ("$p", permission));
        // Only a new database is seeded. An existing account is never reset during startup.
        if (Scalar(db, "SELECT COUNT(*) FROM Roles") == 0)
        {
            Execute(db, "INSERT INTO Roles (Name, IsSystem) VALUES ('Administrator', 1)");
            Execute(db, "INSERT INTO RolePermissions SELECT Roles.Id, Permissions.Name FROM Roles CROSS JOIN Permissions WHERE IsSystem=1");
            Execute(db, "INSERT INTO Users (Username, PasswordHash, RoleId, Enabled, MustChangePassword, Stamp) VALUES ('admin', $hash, 1, 1, 1, $stamp)",
                ("$hash", hasher.HashPassword("", "admin")), ("$stamp", Stamp()));
        }
        // New application permissions also belong to the protected administrator role.
        Execute(db, "INSERT OR IGNORE INTO RolePermissions SELECT Roles.Id, Permissions.Name FROM Roles CROSS JOIN Permissions WHERE IsSystem=1");
        transaction.Commit();
        InitializeSecurity(config);
    }

    private SqliteConnection Open() { var db = new SqliteConnection(connectionString); db.Open(); return db; }
    private static SqliteCommand Command(SqliteConnection db, string sql, params (string, object)[] parameters)
    {
        var cmd = db.CreateCommand(); cmd.CommandText = sql;
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
        return cmd;
    }
    private static void Execute(SqliteConnection db, string sql, params (string, object)[] parameters)
    { using var cmd = Command(db, sql, parameters); cmd.ExecuteNonQuery(); }
    private static long Scalar(SqliteConnection db, string sql, params (string, object)[] parameters)
    { using var cmd = Command(db, sql, parameters); return Convert.ToInt64(cmd.ExecuteScalar()); }
    private static string[] Permissions(SqliteConnection db, long roleId)
    {
        using var cmd = Command(db, "SELECT Permission FROM RolePermissions WHERE RoleId=$id ORDER BY Permission", ("$id", roleId));
        using var reader = cmd.ExecuteReader(); var values = new List<string>();
        while (reader.Read()) values.Add(reader.GetString(0));
        return values.ToArray();
    }
    private static DashboardUser? ReadUser(SqliteConnection db, long id)
    {
        using var cmd = Command(db, "SELECT u.Id, Username, RoleId, r.Name, Enabled, MustChangePassword, Stamp FROM Users u JOIN Roles r ON r.Id=u.RoleId WHERE u.Id=$id", ("$id", id));
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        var user = new DashboardUser(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2), reader.GetString(3),
            reader.GetBoolean(4), reader.GetBoolean(5), reader.GetString(6), []);
        reader.Close();
        return user with { Permissions = Permissions(db, user.RoleId) };
    }
    public DashboardUser? Get(long id) { lock (gate) { using var db = Open(); return ReadUser(db, id); } }

    public int LoginRetryAfter(string ip)
    {
        lock (gate)
        {
            using var db = Open();
            var until = Scalar(db, "SELECT COALESCE(MAX(ExpiresAt), 0) FROM LoginFailures WHERE Ip=$ip AND FailedAttempts >= $max",
                ("$ip", ip), ("$max", maxLoginFailures));
            return (int)Math.Max(0, until - clock.GetUtcNow().ToUnixTimeSeconds());
        }
    }

    public DashboardUser? Authenticate(string? username, string? password, string ip = "local")
    {
        lock (gate)
        {
            if (LoginRetryAfter(ip) > 0) return null;
            using var db = Open(); using var transaction = db.BeginTransaction();
            var now = clock.GetUtcNow().ToUnixTimeSeconds();
            Execute(db, "DELETE FROM LoginFailures WHERE ExpiresAt <= $now", ("$now", now));
            var wellFormed = username is not null && username.Length <= 64 && password is not null && password.Length <= 128;
            using var cmd = Command(db, "SELECT Id, PasswordHash FROM Users WHERE Username=$name", ("$name", wellFormed ? username! : ""));
            using var reader = cmd.ExecuteReader();
            var exists = reader.Read();
            var id = exists ? reader.GetInt64(0) : 0;
            var hash = exists ? reader.GetString(1) : dummyHash;
            reader.Close();
            var valid = wellFormed && hasher.VerifyHashedPassword("", hash, password!) != PasswordVerificationResult.Failed;
            var user = exists ? ReadUser(db, id) : null;
            if (!valid || user is null || !user.Enabled)
            {
                transaction.Commit();
                LoginFailed(ip);
                return null;
            }
            transaction.Commit(); return user;
        }
    }

    public UserView[] Users()
    {
        lock (gate)
        {
            using var db = Open(); using var cmd = Command(db, "SELECT u.Id, Username, RoleId, r.Name, Enabled, MustChangePassword FROM Users u JOIN Roles r ON r.Id=u.RoleId ORDER BY Username");
            using var reader = cmd.ExecuteReader(); var users = new List<UserView>();
            while (reader.Read()) users.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2), reader.GetString(3), reader.GetBoolean(4), reader.GetBoolean(5)));
            return users.ToArray();
        }
    }
    public RoleView[] Roles()
    {
        lock (gate)
        {
            using var db = Open(); using var cmd = Command(db, "SELECT Id, Name, IsSystem FROM Roles ORDER BY Id");
            using var reader = cmd.ExecuteReader(); var roles = new List<RoleView>();
            while (reader.Read()) roles.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetBoolean(2), []));
            reader.Close(); return roles.Select(r => r with { Permissions = Permissions(db, r.Id) }).ToArray();
        }
    }
    public static void ValidatePassword(string? password)
    {
        if (password is null || password.Length is < 12 or > 128 || password.Trim().Length < 12)
            throw new ArgumentException("رمز عبور باید بین ۱۲ تا ۱۲۸ نویسه باشد.");
    }
    public void SaveUser(long? id, SaveUser request, long actorId)
    {
        if (request.Username is null || !Regex.IsMatch(request.Username, @"\A[a-zA-Z0-9_.-]{3,64}\z"))
            throw new ArgumentException("نام کاربری باید ۳ تا ۶۴ حرف لاتین، عدد، نقطه، خط تیره یا زیرخط باشد.");
        if (id is null) ValidatePassword(request.Password);
        lock (gate)
        {
            using var db = Open(); using var transaction = db.BeginTransaction();
            if (Scalar(db, "SELECT COUNT(*) FROM Roles WHERE Id=$id", ("$id", request.RoleId)) != 1)
                throw new ArgumentException("نقش معتبر انتخاب کنید.");
            if (id is not null)
            {
                var previous = ReadUser(db, id.Value) ?? throw new ArgumentException("کاربر پیدا نشد.");
                if (id == actorId && (!request.Enabled || request.RoleId != previous.RoleId))
                    throw new ArgumentException("نمی‌توانید حساب خودتان را غیرفعال یا نقش آن را تغییر دهید.");
                EnsureAdministrator(db, id.Value, request.Enabled, request.RoleId);
                Execute(db, "UPDATE Users SET Username=$name, RoleId=$role, Enabled=$enabled, Stamp=$stamp WHERE Id=$id",
                    ("$name", request.Username), ("$role", request.RoleId), ("$enabled", request.Enabled), ("$stamp", Stamp()), ("$id", id.Value));
            }
            else Execute(db, "INSERT INTO Users (Username, PasswordHash, RoleId, Enabled, MustChangePassword, Stamp) VALUES ($name,$hash,$role,$enabled,1,$stamp)",
                ("$name", request.Username), ("$hash", hasher.HashPassword("", request.Password!)), ("$role", request.RoleId), ("$enabled", request.Enabled), ("$stamp", Stamp()));
            transaction.Commit();
        }
    }
    private static void EnsureAdministrator(SqliteConnection db, long id, bool enabled, long roleId)
    {
        var remainsAdmin = enabled && Scalar(db, "SELECT IsSystem FROM Roles WHERE Id=$id", ("$id", roleId)) == 1;
        if (!remainsAdmin && Scalar(db, "SELECT COUNT(*) FROM Users u JOIN Roles r ON r.Id=u.RoleId WHERE u.Enabled=1 AND r.IsSystem=1 AND u.Id<>$id", ("$id", id)) == 0)
            throw new ArgumentException("حداقل یک مدیر فعال باید باقی بماند.");
    }
    public void SaveRole(long? id, SaveRole request)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 64 || request.Permissions is null ||
            request.Permissions.Length > DashboardPermissions.All.Length || request.Permissions.Any(p => !DashboardPermissions.All.Contains(p)))
            throw new ArgumentException("نام نقش و مجوزهای معتبر وارد کنید.");
        foreach (var permission in request.Permissions.Where(p => !p.EndsWith(".view")))
            if (!request.Permissions.Contains(permission.Split('.')[0] + ".view"))
                throw new ArgumentException("مجوز عملیات به مجوز مشاهدهٔ همان صفحه نیاز دارد.");
        lock (gate)
        {
            using var db = Open(); using var transaction = db.BeginTransaction();
            if (id is not null)
            {
                if (Scalar(db, "SELECT COUNT(*) FROM Roles WHERE Id=$id AND IsSystem=0", ("$id", id.Value)) != 1)
                    throw new ArgumentException("نقش مدیر قابل تغییر نیست یا نقش پیدا نشد.");
                Execute(db, "UPDATE Roles SET Name=$name WHERE Id=$id", ("$name", request.Name.Trim()), ("$id", id.Value));
                Execute(db, "DELETE FROM RolePermissions WHERE RoleId=$id", ("$id", id.Value));
            }
            else
            {
                Execute(db, "INSERT INTO Roles (Name) VALUES ($name)", ("$name", request.Name.Trim()));
                id = Scalar(db, "SELECT last_insert_rowid()");
            }
            foreach (var p in request.Permissions.Distinct())
                Execute(db, "INSERT INTO RolePermissions VALUES ($id,$p)", ("$id", id.Value), ("$p", p));
            transaction.Commit();
        }
    }
    public bool ChangePassword(long id, string stamp, ChangePassword request)
    {
        ValidatePassword(request.NewPassword);
        if (request.CurrentPassword is null || request.CurrentPassword.Length > 128 || request.NewPassword == request.CurrentPassword)
            throw new ArgumentException("رمز جدید باید با رمز فعلی متفاوت باشد.");
        lock (gate)
        {
            using var db = Open(); using var transaction = db.BeginTransaction();
            using var cmd = Command(db, "SELECT PasswordHash FROM Users WHERE Id=$id AND Stamp=$stamp AND Enabled=1", ("$id", id), ("$stamp", stamp));
            var hash = cmd.ExecuteScalar() as string;
            if (hash is null || hasher.VerifyHashedPassword("", hash, request.CurrentPassword) == PasswordVerificationResult.Failed) return false;
            Execute(db, "UPDATE Users SET PasswordHash=$hash, MustChangePassword=0, Stamp=$stamp WHERE Id=$id",
                ("$hash", hasher.HashPassword("", request.NewPassword)), ("$stamp", Stamp()), ("$id", id));
            transaction.Commit(); return true;
        }
    }
    public void ResetPassword(long id, string password)
    {
        ValidatePassword(password);
        lock (gate)
        {
            using var db = Open();
            if (ReadUser(db, id) is null) throw new ArgumentException("کاربر پیدا نشد.");
            Execute(db, "UPDATE Users SET PasswordHash=$hash, MustChangePassword=1, Stamp=$stamp WHERE Id=$id",
                ("$hash", hasher.HashPassword("", password)), ("$stamp", Stamp()), ("$id", id));
        }
    }
}
