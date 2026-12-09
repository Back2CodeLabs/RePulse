using System.Text.Json;
using Microsoft.Extensions.Options;
using Repulse.Api.Options;

namespace Repulse.Api.Services;

/// <summary>
/// Dépôts déclarés inactifs par un administrateur (data/repo-settings.json) : exclus des scans et retirés
/// de tous les écrans (tableau de bord, dépôts, historique, sélection). Par défaut, tout dépôt est actif.
/// </summary>
public class RepoSettingsService
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly string _path;
    private readonly Lock _lock = new();
    private HashSet<string> _inactive;

    public RepoSettingsService(IOptions<AppOptions> app, ILogger<RepoSettingsService> logger)
    {
        _path = Path.Combine(app.Value.DataDir, "repo-settings.json");
        try
        {
            _inactive = File.Exists(_path)
                ? [.. JsonSerializer.Deserialize<Stored>(File.ReadAllText(_path), Json)?.Inactive ?? []]
                : [];
        }
        catch (Exception ex) { logger.LogWarning(ex, "repo-settings.json illisible : tous les dépôts sont considérés actifs"); _inactive = []; }
    }

    public bool IsActive(string repoId) { lock (_lock) return !_inactive.Contains(repoId); }

    public HashSet<string> Inactive { get { lock (_lock) return [.. _inactive]; } }

    public void SetInactive(IEnumerable<string> repoIds)
    {
        lock (_lock)
        {
            _inactive = [.. repoIds.Where(id => !string.IsNullOrWhiteSpace(id))];
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new Stored { Inactive = [.. _inactive.Order()] }, Json));
            File.Move(tmp, _path, overwrite: true);
        }
    }

    private class Stored { public List<string> Inactive { get; set; } = []; }
}
