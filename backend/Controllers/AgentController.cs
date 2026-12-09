using Microsoft.AspNetCore.Mvc;
using Repulse.Api.Services;

namespace Repulse.Api.Controllers;

/// <summary>
/// API pour les agents (clé d'API : « Authorization: Bearer rp_… » ou « X-Api-Key »), aussi utilisable en session.
/// </summary>
[ApiController]
[Route("api/agent")]
[Produces("application/json")]
public class AgentController(AgentService agent) : ControllerBase
{
    /// <summary>Demande d'analyse d'un dépôt.</summary>
    /// <param name="Url">URL Azure DevOps du dépôt (…/{projet}/_git/{dépôt}) — ou à défaut :</param>
    /// <param name="Source">Libellé de la source (optionnel si le nom est unique)</param>
    /// <param name="Project">Projet (optionnel si le nom est unique)</param>
    /// <param name="Repo">Nom ou id du dépôt</param>
    /// <param name="Refresh">true (défaut) : relit le dépôt ; false : résultat en cache (15 min) si disponible</param>
    public record ScanRequest(string? Url, string? Source, string? Project, string? Repo, bool Refresh = true);

    /// <summary>Analyse un dépôt et renvoie failles (score CVSS, version corrective, fichiers) et frameworks (fin de support).</summary>
    [HttpPost("scan")]
    public async Task<IActionResult> Scan([FromBody] ScanRequest req) => await Run(async () =>
        await agent.ScanAsync(await agent.ResolveAsync(req.Url, req.Source, req.Project, req.Repo), req.Refresh));

    /// <summary>Dépôts actifs, filtrables par nom / projet / URL.</summary>
    [HttpGet("repos")]
    public async Task<IActionResult> Repos([FromQuery] string? query) => Ok(await agent.ListReposAsync(query));

    /// <summary>Rapport d'un dépôt d'après le dernier scan complet (sans relancer d'analyse).</summary>
    [HttpGet("report")]
    public async Task<IActionResult> Report([FromQuery] string? url, [FromQuery] string? source, [FromQuery] string? project, [FromQuery] string? repo) =>
        await Run(async () => await agent.LastReportAsync(await agent.ResolveAsync(url, source, project, repo)));

    private async Task<IActionResult> Run(Func<Task<object>> f)
    {
        try { return Ok(await f()); }
        catch (KeyNotFoundException ex) { return NotFound(new { error = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
    }
}
