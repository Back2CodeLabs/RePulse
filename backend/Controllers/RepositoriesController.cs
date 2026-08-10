using Microsoft.AspNetCore.Mvc;
using Repulse.Api.Services;

namespace Repulse.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class RepositoriesController(ScanOrchestrator orchestrator, IEnumerable<AzureDevOpsService> sources) : ControllerBase
{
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
            return repos.Select(r => new { r.Id, r.Name, project = r.Project?.Name ?? "", sourceLabel = s.Label });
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
        return Ok(new { repos = results, scannedAt = orchestrator.LastScanAt, total = results.Count });
    }

    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh([FromQuery] string? source, [FromQuery] string? project, [FromQuery] string? repoIds)
    {
        var filter  = repoIds?.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var results = await orchestrator.GetScanResultsAsync(forceRefresh: true, source, project, filter);
        return Ok(new { repos = results, scannedAt = orchestrator.LastScanAt, total = results.Count });
    }
}
