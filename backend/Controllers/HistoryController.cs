using Microsoft.AspNetCore.Mvc;
using Repulse.Api.Services;

namespace Repulse.Api.Controllers;

[ApiController]
[Route("api/history")]
public class HistoryController(FullScanService fullScan) : ControllerBase
{
    private const string Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>Scans complets (global + par source), avec l'indication des scans archivés (exportables).</summary>
    [HttpGet]
    public IActionResult Get([FromQuery] int days = 30)
    {
        var archived = fullScan.ArchivedStamps();
        return Ok(fullScan.GetHistory(Math.Clamp(days, 1, 3650)).Select(h =>
        {
            var stamp = FullScanService.StampOf(h.ScannedAt);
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
    public IActionResult Export()
    {
        if (fullScan.LastSnapshot is not { } snap) return NotFound(new { error = "Aucun scan complet pour l'instant." });
        var bytes = ExcelExportService.Build(snap.Repos, snap.ScannedAt, "Dernier scan complet (toutes les sources)");
        return File(bytes, Xlsx, $"repulse-scan-complet-{snap.ScannedAt.ToLocalTime():yyyyMMdd-HHmm}.xlsx");
    }

    /// <summary>Export Excel d'un scan archivé.</summary>
    [HttpGet("scans/{stamp}/export")]
    public IActionResult ExportArchived(string stamp)
    {
        if (fullScan.LoadArchived(stamp) is not { } snap) return NotFound(new { error = "Scan introuvable (purgé ou antérieur à l'archivage)." });
        var bytes = ExcelExportService.Build(snap.Repos, snap.ScannedAt, "Scan complet archivé (toutes les sources)");
        return File(bytes, Xlsx, $"repulse-scan-complet-{snap.ScannedAt.ToLocalTime():yyyyMMdd-HHmm}.xlsx");
    }
}
