using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Repulse.Api.Options;

namespace Repulse.Api.Auth;

public class ApiKeyRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>SHA-256 de la clé (la clé elle-même n'est jamais stockée : affichée une seule fois à la création).</summary>
    public string Hash { get; set; } = "";
    public string Prefix { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
}

/// <summary>Clés d'API des agents (data/api-keys.json) : lecture + demande d'analyse, jamais d'administration.</summary>
public class ApiKeyStore(IOptions<AppOptions> app, ILogger<ApiKeyStore> logger)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly Lock _lock = new();
    private string Path_ => Path.Combine(app.Value.DataDir, "api-keys.json");
    private List<ApiKeyRecord>? _keys;
    private DateTime _lastFlush = DateTime.MinValue;

    private List<ApiKeyRecord> Keys
    {
        get
        {
            if (_keys != null) return _keys;
            try { _keys = File.Exists(Path_) ? JsonSerializer.Deserialize<List<ApiKeyRecord>>(File.ReadAllText(Path_), Json) ?? [] : []; }
            catch (Exception ex) { logger.LogWarning(ex, "api-keys.json illisible"); _keys = []; }
            return _keys;
        }
    }

    private void Flush()
    {
        Directory.CreateDirectory(app.Value.DataDir);
        File.WriteAllText(Path_ + ".tmp", JsonSerializer.Serialize(Keys, Json));
        File.Move(Path_ + ".tmp", Path_, overwrite: true);
        _lastFlush = DateTime.UtcNow;
    }

    private static string HashOf(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    public List<ApiKeyRecord> List() { lock (_lock) return [.. Keys.Select(k => new ApiKeyRecord { Id = k.Id, Name = k.Name, Prefix = k.Prefix, CreatedBy = k.CreatedBy, CreatedAt = k.CreatedAt, LastUsedAt = k.LastUsedAt })]; }

    /// <summary>Crée une clé ; renvoie la clé en clair (seule occasion de la voir).</summary>
    public (ApiKeyRecord Record, string Key) Create(string name, string createdBy)
    {
        var key = "rp_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(30)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var rec = new ApiKeyRecord
        {
            Id = Guid.NewGuid().ToString("N")[..12], Name = name.Trim(), Hash = HashOf(key), Prefix = key[..9],
            CreatedBy = createdBy, CreatedAt = DateTime.UtcNow,
        };
        lock (_lock) { Keys.Add(rec); Flush(); }
        return (rec, key);
    }

    public bool Revoke(string id)
    {
        lock (_lock)
        {
            var removed = Keys.RemoveAll(k => k.Id == id) > 0;
            if (removed) Flush();
            return removed;
        }
    }

    /// <summary>Valide une clé (comparaison à temps constant sur l'empreinte) et note sa dernière utilisation.</summary>
    public ApiKeyRecord? Validate(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || !key.StartsWith("rp_")) return null;
        var hash = Encoding.ASCII.GetBytes(HashOf(key));
        lock (_lock)
        {
            var rec = Keys.FirstOrDefault(k => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(k.Hash), hash));
            if (rec == null) return null;
            rec.LastUsedAt = DateTime.UtcNow;
            if (DateTime.UtcNow - _lastFlush > TimeSpan.FromMinutes(5)) Flush(); // pas d'écriture disque à chaque appel
            return rec;
        }
    }
}
