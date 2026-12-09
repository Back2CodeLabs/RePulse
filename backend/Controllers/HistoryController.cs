using Microsoft.AspNetCore.Mvc;
using Repulse.Api.Services;

namespace Repulse.Api.Controllers;

[ApiController]
[Route("api/history")]
public class HistoryController(FullScanService fullScan) : ControllerBase
{
    [HttpGet]
    public IActionResult Get([FromQuery] int days = 30) => Ok(fullScan.GetHistory(Math.Clamp(days, 1, 3650)));

    /// <summary>Dernier scan complet, dépôt par dépôt, regroupé par source.</summary>
    [HttpGet("last")]
    public IActionResult Last() => fullScan.LastScanSummary() is { } s ? Ok(s) : NoContent();

    /// <summary>Export Excel exhaustif du dernier scan complet (tous les dépôts de toutes les sources).</summary>
    [HttpGet("last/export")]
    public IActionResult Export()
    {
        if (fullScan.LastSnapshot is not { } snap) return NotFound(new { error = "Aucun scan complet pour l'instant." });
        var bytes = ExcelExportService.Build(snap.Repos, snap.ScannedAt, "Dernier scan complet (toutes les sources)");
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"repulse-scan-complet-{snap.ScannedAt.ToLocalTime():yyyyMMdd-HHmm}.xlsx");
    }
}
