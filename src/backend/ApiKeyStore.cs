using System.Text.Json;

namespace Dorbit.Monitoring;

public sealed record ApiKeyRecord(string Id, string Name, string[] Permissions, DateTime CreatedAt,
    DateTime? ExpiresAt, DateTime? RevokedAt, DateTime LastSeen, long? UserId)
{
    public bool Active { get; init; }
}

public sealed class ApiKeyStore(IConfiguration config, IHostEnvironment environment)
{
    private readonly string path = Path.GetFullPath(config["ApiKeys:StoragePath"] ?? "data/api-keys.json", environment.ContentRootPath);
    private readonly object gate = new();
    private List<ApiKeyRecord> Read() => File.Exists(path)
        ? JsonSerializer.Deserialize<List<ApiKeyRecord>>(File.ReadAllText(path)) ?? throw new InvalidDataException("Invalid API key store.") : [];
    private void Save(List<ApiKeyRecord> records)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(records));
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public ApiKeyRecord[] List()
    {
        lock (gate) return Read().OrderByDescending(x => x.CreatedAt).Select(record => record with
        {
            Active = record.RevokedAt is null && (record.ExpiresAt is null || record.ExpiresAt > DateTime.UtcNow) &&
                record.LastSeen > DateTime.UtcNow - config.GetValue("Security:IdleTimeout", TimeSpan.FromMinutes(30))
        }).ToArray();
    }
    public void Add(ApiKeyRecord record)
    {
        lock (gate) { var records = Read(); records.Add(record); Save(records); }
    }
    public bool IsActive(string? id)
    {
        lock (gate)
        {
            var records = Read(); var index = records.FindIndex(x => x.Id == id);
            if (index < 0) return false;
            var record = records[index]; var now = DateTime.UtcNow;
            if (record.RevokedAt is not null || record.ExpiresAt <= now ||
                record.LastSeen <= now - config.GetValue("Security:IdleTimeout", TimeSpan.FromMinutes(30))) return false;
            records[index] = record with { LastSeen = now }; Save(records); return true;
        }
    }
    public bool Revoke(string id)
    {
        lock (gate)
        {
            var records = Read();
            var index = records.FindIndex(x => x.Id == id);
            if (index < 0) return false;
            if (records[index].RevokedAt is null)
            {
                records[index] = records[index] with { RevokedAt = DateTime.UtcNow };
                Save(records);
            }
            return true;
        }
    }
}
