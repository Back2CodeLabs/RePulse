using System.Text.RegularExpressions;
using Repulse.Api.Models;

namespace Repulse.Api.Services;

/// <summary>
/// Fonctions exposées aux agents (API /api/agent et serveur MCP /api/mcp) : liste des dépôts, analyse d'un dépôt
/// à la demande, failles d'un dépôt, tableau de bord, fins de support. Lecture seule, à l'exception de l'analyse
/// (lecture du dépôt dans Azure DevOps). Les dépôts déclarés inactifs sont exclus.
/// </summary>
public partial class AgentService(
    IEnumerable<AzureDevOpsService> sources,
    ScanOrchestrator orchestrator,
    FullScanService fullScan,
    RepoSettingsService repoSettings,
    EolService eol)
{
    public record RepoRef(string Source, string Project, string Id, string Name, string WebUrl);

    public async Task<List<RepoRef>> ListReposAsync(string? query = null)
    {
        var lists = await Task.WhenAll(sources.Select(async s => (s, repos: await s.GetRepositoriesAsync())));
        var q = query?.Trim();
        return [.. lists.SelectMany(x => x.repos
                .Where(r => repoSettings.IsActive(r.Id))
                .Select(r => new RepoRef(x.s.Label, r.Project?.Name ?? "", r.Id, r.Name, r.WebUrl)))
            .Where(r => string.IsNullOrEmpty(q) || r.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                     || r.Project.Contains(q, StringComparison.OrdinalIgnoreCase) || r.WebUrl.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.Source).ThenBy(r => r.Project).ThenBy(r => r.Name)];
    }

    /// <summary>
    /// Retrouve un dépôt par son URL Azure DevOps (…/{projet}/_git/{dépôt}), son id, ou source + projet + nom.
    /// Ambiguïté (même nom dans plusieurs projets / sources) : erreur explicite avec les candidats.
    /// </summary>
    public async Task<RepoRef> ResolveAsync(string? url, string? source, string? project, string? repo)
    {
        var all = await ListReposAsync();
        IEnumerable<RepoRef> hits;
        if (!string.IsNullOrWhiteSpace(url))
        {
            var m = GitUrlRegex().Match(Uri.UnescapeDataString(url.Trim()));
            if (!m.Success) throw new ArgumentException("URL non reconnue : attendu …/{projet}/_git/{dépôt}");
            var (p, r) = (m.Groups["project"].Value, m.Groups["repo"].Value);
            hits = all.Where(x => x.Project.Equals(p, StringComparison.OrdinalIgnoreCase) && x.Name.Equals(r, StringComparison.OrdinalIgnoreCase)
                               && Uri.UnescapeDataString(x.WebUrl).StartsWith(Uri.UnescapeDataString(url.Trim()).Split("/_git/")[0], StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            if (string.IsNullOrWhiteSpace(repo)) throw new ArgumentException("Indiquer url, ou repo (nom ou id) avec éventuellement source et project.");
            hits = all.Where(x => (x.Id == repo || x.Name.Equals(repo, StringComparison.OrdinalIgnoreCase))
                               && (string.IsNullOrWhiteSpace(source) || x.Source.Equals(source, StringComparison.OrdinalIgnoreCase))
                               && (string.IsNullOrWhiteSpace(project) || x.Project.Equals(project, StringComparison.OrdinalIgnoreCase)));
        }
        var list = hits.ToList();
        return list.Count switch
        {
            1 => list[0],
            0 => throw new KeyNotFoundException("Dépôt introuvable (ou inactif, ou non visible avec le PAT de la source)."),
            _ => throw new ArgumentException("Plusieurs dépôts correspondent, préciser source et project : "
                                             + string.Join(" ; ", list.Select(x => $"{x.Source} / {x.Project} / {x.Name}"))),
        };
    }

    /// <summary>Analyse un dépôt (refresh = relit Azure DevOps, sinon cache de 15 min) et renvoie un rapport compact.</summary>
    public async Task<object> ScanAsync(RepoRef repo, bool refresh)
    {
        var results = await orchestrator.GetScanResultsAsync(refresh, repo.Source, null, [repo.Id]);
        var r = results.FirstOrDefault() ?? throw new KeyNotFoundException("Dépôt non analysé.");
        await eol.EnrichAsync(r.Branches.SelectMany(b => b.Frameworks));
        return Report(r, DateTime.UtcNow);
    }

    /// <summary>Failles d'un dépôt d'après le dernier scan complet (sans relancer d'analyse).</summary>
    public async Task<object> LastReportAsync(RepoRef repo)
    {
        var snap = fullScan.ActiveSnapshot;
        var r = snap?.Repos.FirstOrDefault(x => x.Id == repo.Id)
                ?? throw new KeyNotFoundException("Dépôt absent du dernier scan complet : utiliser scan_repo.");
        await eol.EnrichAsync(r.Branches.SelectMany(b => b.Frameworks));
        return Report(r, snap!.ScannedAt);
    }

    public Task<object?> DashboardAsync() => Controllers.DashboardController.BuildAsync(fullScan, eol);

    private static object Report(RepoScanResult r, DateTime at) => new
    {
        source = r.SourceLabel, project = r.Project, repo = r.Name, id = r.Id, url = r.WebUrl, analyzedAt = at,
        branches = r.Branches.Where(b => b.Exists).Select(b => new
        {
            branch = b.Name, lastCommit = b.LastCommitId, lastCommitDate = b.LastCommitDate,
            summary = new { b.Vulnerabilities.Critical, b.Vulnerabilities.High, b.Vulnerabilities.Moderate, b.Vulnerabilities.Low, total = b.Vulnerabilities.Total },
            vulnerabilities = b.Vulnerabilities.Packages
                .OrderBy(v => VulnerabilityService.SeverityRank(v.Severity)).ThenByDescending(v => v.Score ?? -1)
                .Select(v => new
                {
                    v.Id, cve = v.Aliases, v.Severity, cvss = v.Score, v.CvssVector, package = v.Name, v.Ecosystem,
                    installed = v.InstalledVersion, direct = v.Direct, fixedIn = v.FixedIn, v.Title, v.Url, files = v.Files,
                    v.Published, internalFix = v.InternalFix, internalFixNote = v.InternalFixNote,
                }),
            internallyFixed = b.Vulnerabilities.InternallyFixed.Select(v => new
            {
                v.Id, cve = v.Aliases, v.Severity, cvss = v.Score, package = v.Name, installed = v.InstalledVersion, v.Published, note = v.InternalFixNote,
            }),
            frameworks = b.Frameworks.Select(f => new
            {
                f.Name, version = f.CurrentVersion, f.CurrentCycle, endOfSupport = f.CurrentEol, f.SupportStatus,
                latest = f.LatestCycle ?? f.LatestVersion, latestEndOfSupport = f.LatestEol, upToDate = f.IsUpToDate,
            }),
            scanErrors = b.Diagnostics.Errors,
        }),
        absentBranches = r.Branches.Where(b => !b.Exists).Select(b => b.Name),
    };

    // https://dev.azure.com/{org}/{projet}/_git/{dépôt}  ou  https://serveur/{collection}/{projet}/_git/{dépôt}
    [GeneratedRegex(@"/(?<project>[^/]+)/_git/(?<repo>[^/?#]+)", RegexOptions.IgnoreCase)]
    private static partial Regex GitUrlRegex();
}
