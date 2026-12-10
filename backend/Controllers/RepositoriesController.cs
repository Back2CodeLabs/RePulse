using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Mvc;
using Repulse.Api.Models;
using Repulse.Api.Services;

namespace Repulse.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class RepositoriesController(ScanOrchestrator orchestrator, IEnumerable<AzureDevOpsService> sources, RepoSettingsService repoSettings) : ControllerBase
{
    /// <summary>
    /// JSON du tableau de bord : sans l'inventaire exhaustif des paquets (ScanDiagnostics.Packages),
    /// qui peut compter des milliers d'entrées par branche et n'est utile qu'à l'export Excel.
    /// </summary>
    internal static readonly JsonSerializerOptions LightJson = new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                ti =>
                {
                    if (ti.Type != typeof(ScanDiagnostics)) return;
                    var packages = ti.Properties.FirstOrDefault(p => p.Name == "packages");
                    if (packages != null) ti.Properties.Remove(packages);
                }
            }
        }
    };

    private static IActionResult Light(object value) => new JsonResult(value, LightJson);

    // List of configured source labels
    [HttpGet("sources")]
    public IActionResult GetSources() =>
        Ok(orchestrator.SourceLabels);

    // Lightweight list of all repos across all (or one) source — no scan
    [HttpGet("available")]
    public async Task<IActionResult> GetAvailable([FromQuery] string? source, [FromQuery] string? project)
    {
        var activeSources = source != null
            ? sources.Where(s => s.Label.Equals(source, StringComparison.OrdinalIgnoreCase))
            : sources;

        var tasks = activeSources.Select(async s =>
        {
            var repos = await s.GetRepositoriesAsync(project);
            return repos.Where(r => repoSettings.IsActive(r.Id)).Select(r => new { r.Id, r.Name, project = r.Project?.Name ?? "", sourceLabel = s.Label });
        });

        var all = await Task.WhenAll(tasks);
        return Ok(all.SelectMany(x => x).OrderBy(r => r.sourceLabel).ThenBy(r => r.Name));
    }

    [HttpGet]
    public async Task<IActionResult> GetAll(
        [FromQuery] string? source,
        [FromQuery] string? project,
        [FromQuery] string? repoIds,
        [FromQuery] bool refresh = false)
    {
        var filter  = repoIds?.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var results = await orchestrator.GetScanResultsAsync(refresh, source, project, filter);
        return Light(new { repos = results, scannedAt = orchestrator.LastScanAt, total = results.Count });
    }

    /// <summary>Export Excel exhaustif des dépôts affichés (même sélection que le tableau de bord, résultats en cache).</summary>
    [HttpGet("export")]
    public async Task<IActionResult> Export([FromQuery] string? source, [FromQuery] string? project, [FromQuery] string? repoIds)
    {
        var filter  = repoIds?.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var results = await orchestrator.GetScanResultsAsync(false, source, project, filter);
        await HttpContext.RequestServices.GetRequiredService<EolService>().EnrichAsync(results.SelectMany(r => r.Branches).SelectMany(b => b.Frameworks));
        var bytes = ExcelExportService.Build(results, orchestrator.LastScanAt, "Dépôts sélectionnés sur le tableau de bord");
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"repulse-scan-{DateTime.Now:yyyyMMdd-HHmm}.xlsx");
    }

    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh([FromQuery] string? source, [FromQuery] string? project, [FromQuery] string? repoIds)
    {
        var filter  = repoIds?.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var results = await orchestrator.GetScanResultsAsync(forceRefresh: true, source, project, filter);
        return Light(new { repos = results, scannedAt = orchestrator.LastScanAt, total = results.Count });
    }
}
