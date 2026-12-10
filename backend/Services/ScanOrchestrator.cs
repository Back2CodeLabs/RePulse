using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using Repulse.Api.Models;
using Repulse.Api.Options;

namespace Repulse.Api.Services;

public class ScanOrchestrator(
    IEnumerable<AzureDevOpsService> sources,
    FrameworkCheckService frameworkCheck,
    VulnerabilityService vulnService,
    IOptions<ScanOptions> scanOptions,
    RepoSettingsService repoSettings,
    InternalFixService internalFixes,
    ILogger<ScanOrchestrator> logger)
{
    private readonly ScanOptions _options = scanOptions.Value;

    // Cache par combinaison de filtres, chacune avec sa propre date de scan
    // (avant : une date globale, qui rafraîchissait à tort les autres entrées du cache).
    private readonly ConcurrentDictionary<string, (List<RepoScanResult> Results, DateTime ScannedAt)> _cache = new();
    private DateTime _lastScanAt = DateTime.MinValue;
    private readonly SemaphoreSlim _scanLock = new(1, 1);

    private TimeSpan CacheTtl => TimeSpan.FromMinutes(Math.Max(0, _options.CacheMinutes));

    public async Task<List<RepoScanResult>> GetScanResultsAsync(
        bool forceRefresh = false,
        string? sourceFilter = null,
        string? projectOverride = null,
        HashSet<string>? repoIdFilter = null)
    {
        var cacheKey = $"{sourceFilter ?? "*"}|{projectOverride ?? "__default__"}|{(repoIdFilter != null ? string.Join(",", repoIdFilter.OrderBy(x => x)) : "")}";

        if (!forceRefresh && _cache.TryGetValue(cacheKey, out var cached) && DateTime.UtcNow - cached.ScannedAt < CacheTtl)
        {
            _lastScanAt = cached.ScannedAt;
            return cached.Results;
        }

        await _scanLock.WaitAsync();
        try
        {
            if (!forceRefresh && _cache.TryGetValue(cacheKey, out cached) && DateTime.UtcNow - cached.ScannedAt < CacheTtl)
            {
                _lastScanAt = cached.ScannedAt;
                return cached.Results;
            }

            var activeSources = sourceFilter != null
                ? sources.Where(s => s.Label.Equals(sourceFilter, StringComparison.OrdinalIgnoreCase)).ToList()
                : sources.ToList();

            var allResults = new List<RepoScanResult>();
            foreach (var src in activeSources)
            {
                var results = await ScanSourceAsync(src, projectOverride, repoIdFilter);
                allResults.AddRange(results);
            }

            allResults = [.. allResults.OrderBy(r => r.SourceLabel).ThenBy(r => r.Name)];
            _lastScanAt = DateTime.UtcNow;
            _cache[cacheKey] = (allResults, _lastScanAt);
            return allResults;
        }
        finally
        {
            _scanLock.Release();
        }
    }

    public DateTime LastScanAt => _lastScanAt;

    /// <summary>Vide le cache des scans (liste des dépôts actifs modifiée).</summary>
    public void ClearCache() => _cache.Clear();

    public IEnumerable<string> SourceLabels => sources.Select(s => s.Label);

    private async Task<List<RepoScanResult>> ScanSourceAsync(AzureDevOpsService devOps, string? project, HashSet<string>? repoIdFilter)
    {
        var repos = await devOps.GetRepositoriesAsync(project);
        repos = repos.Where(r => repoSettings.IsActive(r.Id)).ToList(); // dépôts déclarés inactifs : jamais scannés
        if (repoIdFilter?.Count > 0)
            repos = repos.Where(r => repoIdFilter.Contains(r.Id)).ToList();
        logger.LogInformation("[{Source}] Scanning {Count} repositories", devOps.Label, repos.Count);

        // Chaque dépôt est lu dans SON projet (une source peut couvrir plusieurs projets)
        var tasks = repos.Select(repo => ScanRepositoryAsync(devOps, repo, repo.Project?.Name is { Length: > 0 } p ? p : project));
        var results = await Task.WhenAll(tasks);
        return [.. results];
    }

    private async Task<RepoScanResult> ScanRepositoryAsync(AzureDevOpsService devOps, AzureRepo repo, string? project)
    {
        var result = new RepoScanResult
        {
            Id          = repo.Id,
            Name        = repo.Name,
            Project     = repo.Project?.Name ?? "",
            SourceLabel = devOps.Label,
            WebUrl      = repo.WebUrl
        };

        var branchTasks = _options.BranchList.Select(b => ScanBranchAsync(devOps, repo, b, project));
        result.Branches = [.. await Task.WhenAll(branchTasks)];

        return result;
    }

    private async Task<BranchScanResult> ScanBranchAsync(AzureDevOpsService devOps, AzureRepo repo, string branch, string? project)
    {
        var diag = new ScanDiagnostics();

        var branchRef = await devOps.GetBranchAsync(repo.Id, branch, project);
        if (branchRef == null)
            return new BranchScanResult { Name = branch, Exists = false, Diagnostics = diag };

        var lastCommit = await devOps.GetLastCommitAsync(repo.Id, branch, project);
        var fileList   = await devOps.GetFileListAsync(repo.Id, branch, project);

        diag.TotalFilesFound = fileList.Count;

        var packageJsonPath = FindFile(fileList, "package.json", exclude: ["node_modules"]);
        var packageLockPath = packageJsonPath != null && fileList.Contains(SiblingPath(packageJsonPath, "package-lock.json"))
            ? SiblingPath(packageJsonPath, "package-lock.json") : null;
        var csprojPaths     = FindCsprojPaths(fileList);
        var propsPaths      = fileList.Where(f => f.EndsWith("/Directory.Packages.props", StringComparison.OrdinalIgnoreCase)).ToList();
        var requirementsPath = FindFile(fileList, "requirements.txt", exclude: ["node_modules", "site-packages"]);
        var pomPath         = FindFile(fileList, "pom.xml", exclude: ["node_modules"]);
        var nugetConfigPaths = fileList.Where(f => f.EndsWith("/nuget.config", StringComparison.OrdinalIgnoreCase)).ToList();

        diag.PackageJsonPath   = packageJsonPath;
        diag.PackageLockPath   = packageLockPath;
        diag.CsprojPaths       = csprojPaths;
        diag.PackagesPropsPath = propsPaths.Count > 0 ? string.Join(", ", propsPaths) : null;

        logger.LogDebug("[{Source}] {Repo}/{Branch}: package.json={Pkg}, lock={Lock}, csprojs={Count}, totalFiles={Total}",
            devOps.Label, repo.Name, branch, packageJsonPath ?? "none", packageLockPath ?? "none", csprojPaths.Count, fileList.Count);

        Task<string?> Fetch(string? path) => path != null
            ? devOps.GetFileContentAsync(repo.Id, path, branch, project)
            : Task.FromResult<string?>(null);

        var packageJsonTask  = Fetch(packageJsonPath);
        var lockTask         = Fetch(packageLockPath);
        var requirementsTask = Fetch(requirementsPath);
        var pomTask          = Fetch(pomPath);
        var csprojTasks      = csprojPaths.Select(p => Fetch(p)).ToList();
        var propsTasks       = propsPaths.Select(p => Fetch(p)).ToList();
        var nugetConfigTasks = csprojPaths.Count > 0 ? nugetConfigPaths.Select(p => Fetch(p)).ToList() : [];
        await Task.WhenAll([packageJsonTask, lockTask, requirementsTask, pomTask, .. csprojTasks, .. propsTasks, .. nugetConfigTasks]);

        var packageJson    = packageJsonTask.Result;
        var csprojContents = csprojTasks.Select(t => t.Result).Where(c => c != null).Cast<string>().ToList();
        var packages       = new List<PackageRef>();
        // Fichier(s) qui déclarent chaque paquet : permet de filtrer, dans la consultation du dépôt, les fichiers liés à une faille
        var origins = new Dictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
        void Origin(string eco, string name, string? file)
        {
            if (file == null) return;
            var key = $"{eco}|{name}";
            if (!origins.TryGetValue(key, out var set)) origins[key] = set = new(StringComparer.Ordinal);
            set.Add(file);
        }

        // --- npm : versions installées du lockfile (transitives comprises), sinon package.json
        if (!string.IsNullOrWhiteSpace(packageJson))
        {
            var direct = PackageParsers.NpmManifest(packageJson);
            diag.NpmPackages.AddRange(direct.Select(p => $"{p.Name}@{p.Version}"));
            List<PackageRef>? locked = null;
            if (lockTask.Result is { } lockJson)
            {
                try { locked = PackageParsers.NpmLock(lockJson, packageJson); }
                catch (Exception ex) { diag.Errors.Add($"package-lock.json illisible : {ex.Message}"); }
            }
            packages.AddRange(locked is { Count: > 0 } ? locked : direct);
            foreach (var p in direct) Origin("npm", p.Name, packageJsonPath);
            if (locked is { Count: > 0 }) foreach (var p in locked) Origin("npm", p.Name, packageLockPath);
        }
        else if (packageJsonPath != null)
        {
            diag.Errors.Add($"package.json trouvé à {packageJsonPath} mais contenu vide ou illisible");
        }

        // --- NuGet : PackageReference, versions centralisées (Directory.Packages.props le plus proche)
        var centralByDir = propsPaths.Zip(propsTasks)
            .Where(x => x.Second.Result != null)
            .ToDictionary(x => DirOf(x.First), x => PackageParsers.CentralPackageVersions(x.Second.Result!), StringComparer.OrdinalIgnoreCase);
        foreach (var (path, content) in csprojPaths.Zip(csprojTasks.Select(t => t.Result)))
        {
            if (content == null) continue;
            var central = NearestCentral(path, centralByDir);
            foreach (var (name, version) in CsprojParser.ParsePackages(content))
            {
                var fromCentral = string.IsNullOrEmpty(version) && central != null && central.ContainsKey(name);
                var v = fromCentral ? central![name] : version;
                Origin("NuGet", name, path);
                if (fromCentral) Origin("NuGet", name, NearestCentralPath(path, propsPaths));
                diag.NugetPackages.Add(string.IsNullOrEmpty(v) ? name : $"{name}@{v}");
                if (!string.IsNullOrEmpty(v)) packages.Add(new("NuGet", name, v, true));
                else diag.Errors.Add($"{name} : version introuvable ({path}), non vérifié");
            }
        }

        // --- PyPI / Maven
        if (requirementsTask.Result is { } req)
            foreach (var p in PackageParsers.PipRequirements(req)) { packages.Add(p); Origin(p.Ecosystem, p.Name, requirementsPath); }
        if (pomTask.Result is { } pom)
            foreach (var p in PackageParsers.MavenPom(pom)) { packages.Add(p); Origin(p.Ecosystem, p.Name, pomPath); }
        diag.OtherPackages.AddRange(packages.Where(p => p.Ecosystem is "PyPI" or "Maven").Select(p => $"{p.Ecosystem}:{p.Name}@{p.Version}"));
        diag.Packages = [.. packages
            .Select(p => new PackageEntry { Ecosystem = p.Ecosystem, Name = p.Name, Version = p.Version, Direct = p.Direct })
            .DistinctBy(p => $"{p.Ecosystem}|{p.Name}|{p.Version}")
            .OrderBy(p => p.Ecosystem).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)];

        List<FrameworkCheck> frameworks;
        VulnerabilityReport vulns;
        try { frameworks = await frameworkCheck.CheckFrameworksAsync(packageJson, csprojContents); }
        catch (Exception ex) { diag.Errors.Add($"Framework check error: {ex.Message}"); frameworks = []; }

        try
        {
            vulns = await vulnService.CheckVulnerabilitiesAsync(packages);
            diag.Errors.AddRange(vulns.Errors);
            foreach (var v in vulns.Packages)
                if (origins.TryGetValue($"{v.Ecosystem}|{v.Name}", out var files)) v.Files = [.. files];
            // Paquets corrigés en interne : pas appliqué au dépôt de correctifs lui-même
            if (vulns.Packages.Any(v => v.Ecosystem == "NuGet") && !internalFixes.IsFixRepo(repo.Id))
                vulns = InternalFixService.Apply(vulns, await internalFixes.InventoryAsync(),
                    InternalFixService.DeclaresPrivateFeed(nugetConfigTasks.Select(t => t.Result)));
        }
        catch (Exception ex) { diag.Errors.Add($"Vulnerability check error: {ex.Message}"); vulns = new(); }

        return new BranchScanResult
        {
            Name               = branch,
            Exists             = true,
            LastCommitId       = lastCommit?.CommitId is { Length: > 7 } id ? id[..7] : lastCommit?.CommitId,
            LastCommitMessage  = lastCommit?.Comment,
            LastCommitDate     = lastCommit?.Author?.Date,
            LastCommitAuthor   = lastCommit?.Author?.Name,
            Frameworks         = frameworks,
            Vulnerabilities    = vulns,
            Diagnostics        = diag
        };
    }

    private static string SiblingPath(string path, string fileName) => DirOf(path) + "/" + fileName;
    private static string DirOf(string path) => path[..Math.Max(0, path.LastIndexOf('/'))];

    private static Dictionary<string, string>? NearestCentral(string csprojPath, Dictionary<string, Dictionary<string, string>> byDir)
    {
        for (var dir = DirOf(csprojPath); ; dir = DirOf(dir))
        {
            if (byDir.TryGetValue(dir, out var c)) return c;
            if (dir.Length == 0) return null;
        }
    }

    private static string? NearestCentralPath(string csprojPath, List<string> propsPaths)
    {
        for (var dir = DirOf(csprojPath); ; dir = DirOf(dir))
        {
            var hit = propsPaths.FirstOrDefault(p => DirOf(p).Equals(dir, StringComparison.OrdinalIgnoreCase));
            if (hit != null) return hit;
            if (dir.Length == 0) return null;
        }
    }

    private static string? FindFile(List<string> files, string fileName, string[]? exclude = null)
    {
        return files
            .Where(f => f.EndsWith("/" + fileName, StringComparison.OrdinalIgnoreCase)
                     || f.Equals("/" + fileName, StringComparison.OrdinalIgnoreCase))
            .Where(f => exclude == null || !exclude.Any(ex => f.Contains(ex, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(f => f.Count(c => c == '/'))
            .FirstOrDefault();
    }

    private List<string> FindCsprojPaths(List<string> files)
    {
        var csprojs = files
            .Where(f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (csprojs.Count == 0) return [];

        var filtered = csprojs
            .Where(p => !_options.CsprojExcludeList.Any(x => p.Contains(x, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        return filtered.Count > 0 ? filtered : csprojs.Take(1).ToList();
    }
}
