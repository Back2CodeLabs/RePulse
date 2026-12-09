using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Repulse.Api.Services;

namespace Repulse.Api.Controllers;

/// <summary>US de remédiation dans Azure DevOps : aperçu, puis création (ou validation seule).</summary>
[ApiController]
[Route("api/remediation")]
public class RemediationController(RemediationService remediation) : ControllerBase
{
    public record CreateBody(string Source, string Project, string RepoId, string Branch, List<string>? VulnKeys,
                             string Type, string? Title, bool ValidateOnly = false);

    /// <summary>Aperçu de l'US (titre, description, critères), types de work items disponibles et US déjà créées pour ce dépôt.</summary>
    [HttpPost("preview")]
    public async Task<IActionResult> Preview([FromBody] RemediationRequest req)
    {
        try
        {
            var (repo, branch, vulns) = await remediation.ResolveAsync(req);
            var draft = remediation.BuildDraft(repo, branch, vulns);
            List<string> types = []; string? typesError = null;
            try { types = await remediation.Source(req.Source).GetWorkItemTypesAsync(repo.Project); }
            catch (Exception ex) { typesError = ex.Message; }
            return Ok(new
            {
                draft.Title, draft.DescriptionHtml, draft.AcceptanceHtml, draft.Priority, draft.Tags,
                project = repo.Project, types, defaultType = RemediationService.PreferredType(types), typesError,
                count = vulns.Count,
                existing = remediation.Records(repo.Id),
            });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { error = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateBody body)
    {
        if (string.IsNullOrWhiteSpace(body.Type)) return BadRequest(new { error = "Type de work item requis." });
        var req = new RemediationRequest(body.Source, body.Project, body.RepoId, body.Branch, body.VulnKeys);
        try
        {
            var (repo, branch, vulns) = await remediation.ResolveAsync(req);
            var draft = remediation.BuildDraft(repo, branch, vulns);
            if (!string.IsNullOrWhiteSpace(body.Title)) draft = draft with { Title = body.Title.Trim()[..Math.Min(body.Title.Trim().Length, 255)] };
            var user = User.FindFirstValue(ClaimTypes.Email) ?? User.Identity?.Name ?? "?";
            var rec = await remediation.CreateAsync(req, body.Type, draft, user, body.ValidateOnly);
            return Ok(new { rec.WorkItemId, rec.Url, rec.Type, validateOnly = body.ValidateOnly });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { error = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
        catch (InvalidOperationException ex) { return StatusCode(502, new { error = ex.Message }); }
    }

    /// <summary>US déjà créées depuis RePulse pour un dépôt.</summary>
    [HttpGet("{repoId}")]
    public IActionResult Existing(string repoId) => Ok(remediation.Records(repoId));
}
