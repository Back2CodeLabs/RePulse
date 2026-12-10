using Microsoft.AspNetCore.Mvc;
using Repulse.Api.Models;
using Repulse.Api.Services;

namespace Repulse.Api.Controllers;

/// <summary>
/// Tableau de bord d'accueil, calculé sur le dernier scan complet (tous les dépôts de toutes les sources).
/// Deux volets distincts : sécurité (CVE) et obsolescence (montées de version, fins de support).
/// Les branches d'un même dépôt sont fusionnées : une faille ou un framework présent sur develop et master compte une fois.
/// </summary>
[ApiController]
[Route("api/dashboard")]
public class DashboardController(FullScanService fullScan, EolService eol) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get() => await BuildAsync(fullScan, eol) is { } d ? Ok(d) : NoContent();

    /// <summary>Données du tableau de bord (null sans scan complet) : partagé avec l'API agents / MCP.</summary>
    public static async Task<object?> BuildAsync(FullScanService fullScan, EolService eol)
    {
        if (fullScan.ActiveSnapshot is not { } snap) return null;

        // Fins de support recalculées à l'affichage (cache 12 h) : valables aussi pour les scans
        // antérieurs à la 1.4.0, et toujours à jour même si le dernier scan date un peu.
        await eol.EnrichAsync(snap.Repos.SelectMany(r => r.Branches).SelectMany(b => b.Frameworks));

        var repos = snap.Repos.Select(r =>
        {
            var branches = r.Branches.Where(b => b.Exists).ToList();
            var vulns = branches.SelectMany(b => b.Vulnerabilities.Packages)
                .DistinctBy(v => $"{v.Ecosystem}|{v.Name}|{v.InstalledVersion}|{(v.Id != "" ? v.Id : v.Title)}").ToList();
            var fws = branches.SelectMany(b => b.Frameworks.Select(f => (Branch: b.Name, F: f)))
                .GroupBy(x => $"{x.F.Name}|{x.F.CurrentVersion}")
                .Select(g => (g.First().F, Branches: g.Select(x => x.Branch).Distinct().ToList())).ToList();
            return (Repo: r, Vulns: vulns, Fws: fws);
        }).ToList();

        int Sev(IEnumerable<VulnerablePackage> v, string s) => v.Count(x => x.Severity == s);

        var security = new
        {
            critical = repos.Sum(r => Sev(r.Vulns, "critical")),
            high = repos.Sum(r => Sev(r.Vulns, "high")),
            moderate = repos.Sum(r => Sev(r.Vulns, "moderate")),
            low = repos.Sum(r => Sev(r.Vulns, "low")),
            reposAffected = repos.Count(r => r.Vulns.Count > 0),
            reposCritical = repos.Count(r => r.Vulns.Any(v => v.Severity == "critical")),
            transitive = repos.Sum(r => r.Vulns.Count(v => !v.Direct)),
            fixable = repos.Sum(r => r.Vulns.Count(v => v.FixedIn != "")),
            internallyFixed = repos.Sum(r => r.Repo.Branches.Where(b => b.Exists).SelectMany(b => b.Vulnerabilities.InternallyFixed)
                .DistinctBy(v => $"{v.Ecosystem}|{v.Name}|{v.InstalledVersion}|{v.Id}").Count()),
            toCheck = repos.Sum(r => r.Vulns.Count(v => v.InternalFix == "check")),
            topRepos = repos.Where(r => r.Vulns.Count > 0)
                .OrderByDescending(r => Sev(r.Vulns, "critical")).ThenByDescending(r => Sev(r.Vulns, "high")).ThenByDescending(r => r.Vulns.Count)
                .Take(10)
                .Select(r => new
                {
                    r.Repo.Id, r.Repo.Name, r.Repo.Project, source = r.Repo.SourceLabel,
                    critical = Sev(r.Vulns, "critical"), high = Sev(r.Vulns, "high"), moderate = Sev(r.Vulns, "moderate"), low = Sev(r.Vulns, "low"),
                }),
            // Avis les plus répandus : une mise à jour corrige plusieurs dépôts d'un coup
            topAdvisories = repos.SelectMany(r => r.Vulns.Select(v => (r.Repo, V: v)))
                .GroupBy(x => x.V.Id != "" ? x.V.Id : x.V.Title)
                .Select(g => new
                {
                    id = g.First().V.Id, g.First().V.Title, g.First().V.Severity, score = g.Max(x => x.V.Score), vector = g.First().V.CvssVector, package = g.First().V.Name, ecosystem = g.First().V.Ecosystem,
                    cve = g.First().V.Aliases, fixedIn = g.First().V.FixedIn, url = g.First().V.Url,
                    repos = g.Select(x => x.Repo).DistinctBy(r => r.Id)
                             .Select(r => new { r.Id, r.Name, r.Project, source = r.SourceLabel }).OrderBy(r => r.Name),
                })
                .OrderBy(a => VulnerabilityService.SeverityRank(a.Severity)).ThenByDescending(a => a.score ?? -1).ThenByDescending(a => a.repos.Count())
                .Take(15),
        };

        var allFw = repos.SelectMany(r => r.Fws.Select(f => (r.Repo, f.F, f.Branches))).ToList();
        var obsolescence = new
        {
            eol = allFw.Count(x => x.F.SupportStatus == "eol"),
            endingSoon = allFw.Count(x => x.F.SupportStatus == "ending-soon"),
            outdated = allFw.Count(x => x.F.SupportStatus is "supported" or "unknown" && !x.F.IsUpToDate),
            upToDate = allFw.Count(x => x.F.SupportStatus is "supported" or "unknown" && x.F.IsUpToDate),
            // Une ligne par framework et cycle installé, avec les dépôts concernés
            components = allFw
                .GroupBy(x => $"{x.F.Name}|{x.F.CurrentCycle ?? x.F.CurrentVersion}")
                .Select(g =>
                {
                    var f = g.First().F;
                    return new
                    {
                        f.Name, f.Type, cycle = f.CurrentCycle ?? f.CurrentVersion,
                        versions = g.Select(x => x.F.CurrentVersion).Distinct().OrderBy(v => v),
                        f.CurrentEol, f.CurrentEolKnown, f.CurrentSupportEnd,
                        f.LatestCycle, f.LatestVersion, f.LatestEol, f.LatestEolKnown, f.SupportStatus,
                        isUpToDate = g.All(x => x.F.IsUpToDate),
                        repos = g.Select(x => new { x.Repo.Id, x.Repo.Name, x.Repo.Project, source = x.Repo.SourceLabel, x.Branches })
                                 .DistinctBy(x => x.Id).OrderBy(x => x.Name),
                    };
                })
                .OrderBy(c => c.SupportStatus switch { "eol" => 0, "ending-soon" => 1, "unknown" => 3, _ => 2 })
                .ThenBy(c => c.isUpToDate).ThenBy(c => c.CurrentEol ?? DateOnly.MaxValue).ThenBy(c => c.Name),
        };

        return new
        {
            snap.ScannedAt,
            repoCount = snap.Repos.Count,
            sources = snap.Repos.Select(r => r.SourceLabel).Distinct().OrderBy(s => s),
            security,
            obsolescence,
            eolErrors = EolService.LastErrors.Select(e => new { product = e.Key, error = e.Value }),
        };
    }
}
