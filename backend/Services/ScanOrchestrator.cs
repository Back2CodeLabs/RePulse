using Repulse.Api.Models;

namespace Repulse.Api.Services;

public class ScanOrchestrator(
    IEnumerable<AzureDevOpsService> sources,
    FrameworkCheckService frameworkCheck,
    VulnerabilityService vulnService,
    ILogger<ScanOrchestrator> logger)
{
    private static readonly string[] BranchNames = ["develop", "staging", "master"];

    private static readonly Dictionary<string, List<RepoScanResult>> Cache = [];
    private static DateTime _lastScanAt = DateTime.MinValue;
    private static readonly SemaphoreSlim ScanLock = new(1, 1);

    public async Task<List<RepoScanResult>> GetScanResultsAsync(
        bool forceRefresh = false,
        string? sourceFilter = null,
        string? projectOverride = null,
        HashSet<string>? repoIdFilter = null)
    {
        var cacheKey = $"{sourceFilter ?? "*"}|{projectOverride ?? "__default__"}|{(repoIdFilter != null ? string.Join(",", repoIdFilter.OrderBy(x => x)) : "")}";

        if (!forceRefresh && Cache.TryGetValue(cacheKey, out var cached) && DateTime.UtcNow - _lastScanAt < TimeSpan.FromMinutes(15))
            return cached;

        await ScanLock.WaitAsync();
        try
        {
            if (!forceRefresh && Cache.TryGetValue(cacheKey, out cached) && DateTime.UtcNow - _lastScanAt < TimeSpan.FromMinutes(15))
                return cached;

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
            Cache[cacheKey] = allResults;
            _lastScanAt = DateTime.UtcNow;
            return allResults;
        }
        finally
        {
            ScanLock.Release();
        }
    }

    public DateTime LastScanAt => _lastScanAt;

    public IEnumerable<string> SourceLabels => sources.Select(s => s.Label);

    private async Task<List<RepoScanResult>> ScanSourceAsync(AzureDevOpsService devOps, string? project, HashSet<string>? repoIdFilter)
    {
        var repos = await devOps.GetRepositoriesAsync(project);
        if (repoIdFilter?.Count > 0)
            repos = repos.Where(r => repoIdFilter.Contains(r.Id)).ToList();
        logger.LogInformation("[{Source}] Scanning {Count} repositories", devOps.Label, repos.Count);

        var tasks = repos.Select(repo => ScanRepositoryAsync(devOps, repo, project));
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

        var branchTasks = BranchNames.Select(b => ScanBranchAsync(devOps, repo, b, project));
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
        var csprojPaths     = FindCsprojPaths(fileList);

        diag.PackageJsonPath = packageJsonPath;
        diag.CsprojPaths     = csprojPaths;

        logger.LogDebug("[{Source}] {Repo}/{Branch}: package.json={Pkg}, csprojs={Count}, totalFiles={Total}",
            devOps.Label, repo.Name, branch, packageJsonPath ?? "none", csprojPaths.Count, fileList.Count);

        var fetchTasks = new List<Task<string?>>
        {
            packageJsonPath != null
                ? devOps.GetFileContentAsync(repo.Id, packageJsonPath, branch, project)
                : Task.FromResult<string?>(null)
        };
        foreach (var cp in csprojPaths)
            fetchTasks.Add(devOps.GetFileContentAsync(repo.Id, cp, branch, project));

        var fetched        = await Task.WhenAll(fetchTasks);
        var packageJson    = fetched[0];
        var csprojContents = fetched.Skip(1).Where(c => c != null).Cast<string>().ToList();

        // Populate npm packages for diagnostics
        if (!string.IsNullOrWhiteSpace(packageJson))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(packageJson);
                var root = doc.RootElement;
                foreach (var section in new[] { "dependencies", "devDependencies" })
                {
                    if (!root.TryGetProperty(section, out var deps)) continue;
                    foreach (var dep in deps.EnumerateObject())
                        diag.NpmPackages.Add($"{dep.Name}@{dep.Value.GetString()}");
                }
            }
            catch (Exception ex) { diag.Errors.Add($"package.json parse error: {ex.Message}"); }
        }
        else if (packageJsonPath != null)
        {
            diag.Errors.Add($"package.json trouvé à {packageJsonPath} mais contenu vide ou illisible");
        }

        // Populate nuget packages for diagnostics
        foreach (var (content, path) in csprojContents.Zip(csprojPaths))
        {
            try
            {
                var matches = System.Text.RegularExpressions.Regex.Matches(
                    content,
                    @"<PackageReference\s+Include=""([^""]+)""\s+Version=""([^""]+)""",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                foreach (System.Text.RegularExpressions.Match m in matches)
                    diag.NugetPackages.Add($"{m.Groups[1].Value}@{m.Groups[2].Value}");
            }
            catch (Exception ex) { diag.Errors.Add($"{path} parse error: {ex.Message}"); }
        }

        List<FrameworkCheck> frameworks;
        VulnerabilityReport vulns;
        try { frameworks = await frameworkCheck.CheckFrameworksAsync(packageJson, csprojContents); }
        catch (Exception ex) { diag.Errors.Add($"Framework check error: {ex.Message}"); frameworks = []; }

        try { vulns = await vulnService.CheckVulnerabilitiesAsync(packageJson, csprojContents); }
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

    private static string? FindFile(List<string> files, string fileName, string[]? exclude = null)
    {
        return files
            .Where(f => f.EndsWith("/" + fileName, StringComparison.OrdinalIgnoreCase)
                     || f.Equals("/" + fileName, StringComparison.OrdinalIgnoreCase))
            .Where(f => exclude == null || !exclude.Any(ex => f.Contains(ex, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(f => f.Count(c => c == '/'))
            .FirstOrDefault();
    }

    private static List<string> FindCsprojPaths(List<string> files)
    {
        var csprojs = files
            .Where(f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (csprojs.Count == 0) return [];

        var filtered = csprojs.Where(p =>
        {
            var lower = p.ToLowerInvariant();
            return !lower.Contains("test") &&
                   !lower.Contains("unittest") &&
                   !lower.Contains(".import.promoteur.") &&
                   !lower.Contains(".import.providers.") &&
                   !lower.Contains("oldcrm");
        }).ToList();

        return filtered.Count > 0 ? filtered : csprojs.Take(1).ToList();
    }
}
