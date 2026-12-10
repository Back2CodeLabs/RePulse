using Microsoft.AspNetCore.Mvc;
using Repulse.Api.Services;

namespace Repulse.Api.Controllers;

[ApiController]
[Route("api/history")]
public class HistoryController(FullScanService fullScan, RepoSettingsService repoSettings, EolService eol) : ControllerBase
{
    private const string Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>Scans complets (global + par source), avec l'indication des scans archivés (exportables).</summary>
    [HttpGet]
    public IActionResult Get([FromQuery] int days = 30)
    {
        var archived = fullScan.ArchivedStamps();
        var inactive = repoSettings.Inactive;
        return Ok(fullScan.GetHistory(Math.Clamp(days, 1, 3650)).Select(h =>
        {
            var stamp = FullScanService.StampOf(h.ScannedAt);
            // Dépôts déclarés inactifs retirés a posteriori (scans 1.4.0+ qui ont le détail par dépôt)
            if (inactive.Count > 0 && h.ByRepo.Count > 0)
            {
                var active = h.ByRepo.Where(r => !inactive.Contains(r.RepoId)).ToList();
                SourceSummary Sum(string source, List<RepoSummary> l) => new()
                {
                    Source = source, RepoCount = l.Count, Critical = l.Sum(r => r.Critical), High = l.Sum(r => r.High),
                    Moderate = l.Sum(r => r.Moderate), Low = l.Sum(r => r.Low), OutdatedFrameworks = l.Sum(r => r.OutdatedFrameworks),
                    EolFrameworks = l.Sum(r => r.EolFrameworks), EndingSoonFrameworks = l.Sum(r => r.EndingSoonFrameworks),
                };
                var t = Sum("", active);
                var bySource = active.GroupBy(r => r.Source).OrderBy(g => g.Key).Select(g => Sum(g.Key, [.. g])).ToList();
                return (object)new
                {
                    h.ScannedAt, h.Trigger, t.RepoCount, t.Critical, t.High, t.Moderate, t.Low, t.OutdatedFrameworks,
                    t.EolFrameworks, t.EndingSoonFrameworks, h.DurationSeconds, h.NewAlerts, BySource = bySource,
                    stamp, archived = archived.Contains(stamp),
                };
            }
            return new
            {
                h.ScannedAt, h.Trigger, h.RepoCount, h.Critical, h.High, h.Moderate, h.Low, h.OutdatedFrameworks,
                h.EolFrameworks, h.EndingSoonFrameworks, h.DurationSeconds, h.NewAlerts, h.BySource,
                stamp, archived = archived.Contains(stamp),
            };
        }));
    }

    /// <summary>Évolution d'un dépôt dans le temps.</summary>
    [HttpGet("repo/{repoId}")]
    public IActionResult Repo(string repoId, [FromQuery] int days = 90) => Ok(fullScan.RepoSeries(repoId, Math.Clamp(days, 1, 3650)));

    /// <summary>Dernier scan complet, dépôt par dépôt, regroupé par source.</summary>
    [HttpGet("last")]
    public IActionResult Last() => fullScan.LastScanSummary() is { } s ? Ok(s) : NoContent();

    /// <summary>Export Excel exhaustif du dernier scan complet (tous les dépôts de toutes les sources).</summary>
    [HttpGet("last/export")]
    public async Task<IActionResult> Export()
    {
        if (fullScan.ActiveSnapshot is not { } snap) return NotFound(new { error = "Aucun scan complet pour l'instant." });
        await eol.EnrichAsync(snap.Repos.SelectMany(r => r.Branches).SelectMany(b => b.Frameworks));
        var bytes = ExcelExportService.Build(snap.Repos, snap.ScannedAt, "Dernier scan complet (toutes les sources)");
        return File(bytes, Xlsx, $"repulse-scan-complet-{snap.ScannedAt.ToLocalTime():yyyyMMdd-HHmm}.xlsx");
    }

    /// <summary>Export Excel d'un scan archivé.</summary>
    [HttpGet("scans/{stamp}/export")]
    public async Task<IActionResult> ExportArchived(string stamp)
    {
        if (fullScan.LoadArchived(stamp) is not { } snap) return NotFound(new { error = "Scan introuvable (purgé ou antérieur à l'archivage)." });
        await eol.EnrichAsync(snap.Repos.SelectMany(r => r.Branches).SelectMany(b => b.Frameworks));
        var bytes = ExcelExportService.Build(snap.Repos, snap.ScannedAt, "Scan complet archivé (toutes les sources)");
        return File(bytes, Xlsx, $"repulse-scan-complet-{snap.ScannedAt.ToLocalTime():yyyyMMdd-HHmm}.xlsx");
    }
}
