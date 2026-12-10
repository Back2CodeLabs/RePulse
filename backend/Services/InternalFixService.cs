using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Repulse.Api.Models;
using Repulse.Api.Options;

namespace Repulse.Api.Services;

/// <summary>Paquet corrigé en interne : même nom et même version que l'original, servi par le flux NuGet privé.</summary>
public record InternalFix(string Name, string Version, string Source, string RepoName, string Path, DateTime? PatchedAt, string Origin);

/// <summary>
/// Dépôts de paquets corrigés en interne (ex. un dépôt organisé en /{Paquet}/{version}/…). Leur inventaire neutralise,
/// dans les autres dépôts, les failles NuGet portant sur le même paquet et la même version :
/// - avis publié avant la date du correctif (dernier commit du dossier) → « corrigé en interne », hors compteurs ;
/// - avis publié après → reste compté, marqué « à vérifier » (faille peut-être postérieure au correctif).
/// Configuration : data/internal-fixes.json (Admin).
/// </summary>
public partial class InternalFixService(
    IEnumerable<AzureDevOpsService> sources,
    IOptions<AppOptions> app,
    IOptions<ScanOptions> scan,
    ILogger<InternalFixService> logger)
{
    public record FixRepo(string Source, string RepoId);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _load = new(1, 1);
    private List<FixRepo>? _repos;
    private (Dictionary<string, InternalFix> Map, DateTime At)? _inventory;
    private string StorePath => Path.Combine(app.Value.DataDir, "internal-fixes.json");

    public List<FixRepo> Repos
    {
        get
        {
            lock (_lock)
            {
                if (_repos != null) return [.. _repos];
                try { _repos = File.Exists(StorePath) ? JsonSerializer.Deserialize<Stored>(File.ReadAllText(StorePath), Json)?.Repos ?? [] : []; }
                catch (Exception ex) { logger.LogWarning(ex, "internal-fixes.json illisible"); _repos = []; }
                return [.. _repos];
            }
        }
    }

    public void SetRepos(IEnumerable<FixRepo> repos)
    {
        lock (_lock)
        {
            _repos = [.. repos.Where(r => !string.IsNullOrWhiteSpace(r.RepoId)).DistinctBy(r => r.RepoId)];
            Directory.CreateDirectory(app.Value.DataDir);
            File.WriteAllText(StorePath + ".tmp", JsonSerializer.Serialize(new Stored { Repos = _repos }, Json));
            File.Move(StorePath + ".tmp", StorePath, overwrite: true);
            _inventory = null;
        }
    }

    public bool IsFixRepo(string repoId) => Repos.Any(r => r.RepoId == repoId);

    /// <summary>Inventaire (cache 30 min) : clé « nom|version » en minuscules.</summary>
    public async Task<Dictionary<string, InternalFix>> InventoryAsync(bool refresh = false)
    {
        if (!refresh && _inventory is { } inv && DateTime.UtcNow - inv.At < TimeSpan.FromMinutes(30)) return inv.Map;
        await _load.WaitAsync();
        try
        {
            if (!refresh && _inventory is { } inv2 && DateTime.UtcNow - inv2.At < TimeSpan.FromMinutes(30)) return inv2.Map;
            var map = new Dictionary<string, InternalFix>(StringComparer.OrdinalIgnoreCase);
            foreach (var fr in Repos)
            {
                try { foreach (var f in await ReadRepoAsync(fr)) map.TryAdd(Key(f.Name, f.Version), f); }
                catch (Exception ex) { logger.LogWarning(ex, "Inventaire des correctifs internes : {Repo} illisible", fr.RepoId); }
            }
            _inventory = (map, DateTime.UtcNow);
            return map;
        }
        finally { _load.Release(); }
    }

    private static string Key(string name, string version) => $"{name}|{NormVersion(version)}".ToLowerInvariant();
    private static string NormVersion(string v) { v = v.Trim().TrimStart('[', 'v').TrimEnd(']'); return v.Count(c => c == '.') == 1 ? v + ".0" : v; }

    private async Task<List<InternalFix>> ReadRepoAsync(FixRepo fr)
    {
        var src = sources.FirstOrDefault(s => s.Label.Equals(fr.Source, StringComparison.OrdinalIgnoreCase));
        if (src == null) return [];
        var repo = (await src.GetRepositoriesAsync()).FirstOrDefault(r => r.Id == fr.RepoId);
        if (repo == null) return [];
        var project = repo.Project?.Name ?? "";
        // Branche : la première des branches scannées qui existe (main/master…)
        string? branch = null;
        foreach (var b in scan.Value.BranchList.Concat(["main", "master"]).Distinct())
            if (await src.GetBranchAsync(repo.Id, b, project) != null) { branch = b; break; }
        if (branch == null) return [];
        var files = await src.GetFileListAsync(repo.Id, branch, project);
        return await Inventory(files, async folder =>
            (await src.GetCommitsAsync(repo.Id, project, branch, folder, 1)).FirstOrDefault()?.Author?.Date,
            fr.Source, repo.Name);
    }

    /// <summary>
    /// Paquets déduits de l'arborescence : dossiers /{Paquet}/{version}/, fichiers {id}.{version}.nupkg, et sous-paquets
    /// {Paquet}.Xxx.csproj d'un dossier versionné (ex. IdentityServer4.EntityFramework sous /IdentityServer4/3.1.1/).
    /// </summary>
    public static async Task<List<InternalFix>> Inventory(List<string> files, Func<string, Task<DateTime?>> patchDate, string source, string repoName)
    {
        var found = new Dictionary<string, (string Name, string Version, string Folder, string Origin)>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, string version, string folder, string origin) => found.TryAdd(Key(name, version), (name, version, folder, origin));
        foreach (var f in files)
        {
            var parts = f.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i + 1 < parts.Length; i++)
            {
                if (!VersionRegex().IsMatch(parts[i + 1]) || VersionRegex().IsMatch(parts[i])) continue;
                var (pkg, ver) = (parts[i], parts[i + 1]);
                var folder = "/" + string.Join('/', parts[..(i + 2)]);
                Add(pkg, ver, folder, "dossier");
                var file = parts[^1];
                if (file.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                {
                    var id = file[..^7];
                    // Projets de tests / benchmarks des sources corrigées : jamais publiés comme paquets
                    if (id.StartsWith(pkg + ".", StringComparison.OrdinalIgnoreCase) && !TestProjectRegex().IsMatch(id)) Add(id, ver, folder, "projet");
                }
                break;
            }
            var m = NupkgRegex().Match(parts.Length > 0 ? parts[^1] : "");
            if (m.Success && !parts[^1].EndsWith(".symbols.nupkg", StringComparison.OrdinalIgnoreCase))
                Add(m.Groups["id"].Value, m.Groups["v"].Value, "/" + string.Join('/', parts[..^1]), "nupkg");
        }
        var dates = new Dictionary<string, DateTime?>();
        var result = new List<InternalFix>();
        foreach (var (name, version, folder, origin) in found.Values)
        {
            if (!dates.TryGetValue(folder, out var d)) dates[folder] = d = await patchDate(folder);
            result.Add(new InternalFix(name, version, source, repoName, folder, d, origin));
        }
        return result;
    }

    /// <summary>
    /// Applique les correctifs internes au rapport d'une branche. feedDeclared : le dépôt a un nuget.config avec un flux
    /// autre que nuget.org (sinon une remarque est ajoutée, le flux pouvant être déclaré au niveau machine).
    /// </summary>
    public static VulnerabilityReport Apply(VulnerabilityReport report, Dictionary<string, InternalFix> inventory, bool feedDeclared)
    {
        if (inventory.Count == 0) return report;
        var keep = new List<VulnerablePackage>();
        var fixedList = new List<VulnerablePackage>();
        foreach (var v in report.Packages)
        {
            if (v.Ecosystem != "NuGet" || !inventory.TryGetValue(Key(v.Name, v.InstalledVersion), out var fix)) { keep.Add(v); continue; }
            var note = $"{fix.RepoName}{fix.Path}" + (fix.PatchedAt is { } at ? $" (corrigé le {at:dd/MM/yyyy})" : "")
                     + (feedDeclared ? "" : " — aucun nuget.config déclarant un flux privé dans ce dépôt");
            var after = v.Published != null && fix.PatchedAt != null && v.Published > fix.PatchedAt;
            v.InternalFix = after ? "check" : "fixed";
            v.InternalFixNote = after ? $"avis publié le {v.Published:dd/MM/yyyy}, après le correctif interne {note}" : note;
            (after ? keep : fixedList).Add(v);
        }
        if (fixedList.Count == 0 && keep.All(v => v.InternalFix == null)) return report;
        var rebuilt = VulnerabilityService.BuildReport(keep);
        rebuilt.Errors = report.Errors;
        rebuilt.InternallyFixed = [.. fixedList.OrderBy(v => VulnerabilityService.SeverityRank(v.Severity)).ThenBy(v => v.Name)];
        return rebuilt;
    }

    /// <summary>Un nuget.config du dépôt déclare-t-il un flux autre que nuget.org ?</summary>
    public static bool DeclaresPrivateFeed(IEnumerable<string?> nugetConfigs) =>
        nugetConfigs.Any(c => c != null && FeedRegex().Matches(c).Any(m => !m.Groups[1].Value.Contains("nuget.org", StringComparison.OrdinalIgnoreCase)));

    [GeneratedRegex(@"^\d+\.\d+(\.\d+){0,2}(-[0-9A-Za-z.\-]+)?$")]
    private static partial Regex VersionRegex();
    [GeneratedRegex(@"^(?<id>.+?)\.(?<v>\d+\.\d+(\.\d+){0,2}(-[0-9A-Za-z.\-]+)?)\.nupkg$", RegexOptions.IgnoreCase)]
    private static partial Regex NupkgRegex();
    [GeneratedRegex(@"(\.|^)(Unit|Integration|DI)?Tests?$|Benchmarks?$|\.Samples?$", RegexOptions.IgnoreCase)]
    private static partial Regex TestProjectRegex();
    [GeneratedRegex(@"<add\s[^>]*value\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex FeedRegex();

    private class Stored { public List<FixRepo> Repos { get; set; } = []; }
}
