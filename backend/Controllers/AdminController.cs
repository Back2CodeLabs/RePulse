using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Repulse.Api.Auth;
using Repulse.Api.Options;
using Repulse.Api.Services;

namespace Repulse.Api.Controllers;

[ApiController]
[Route("api/admin")]
[Authorize(Policy = "admin")]
public class AdminController(
    UserStore users,
    MailService mail,
    FullScanService fullScan,
    IEnumerable<AzureDevOpsService> sources,
    RepoSettingsService repoSettings,
    ApiKeyStore apiKeys,
    InternalFixService internalFixes,
    ScanOrchestrator orchestrator,
    VulnerabilityService vulns,
    IOptions<AuthOptions> auth,
    IOptions<ScheduleOptions> schedule) : ControllerBase
{
    public record UserBody(string? Email, string? Role);
    public record TestMailBody(string? To);
    public record ReposBody(List<string>? Inactive);
    public record FixReposBody(List<InternalFixService.FixRepo>? Repos);

    /// <summary>Dépôts de paquets corrigés en interne et inventaire déduit (paquet, version, date du correctif).</summary>
    [HttpGet("internal-fixes")]
    public async Task<IActionResult> InternalFixes([FromQuery] bool refresh = false) =>
        Ok(new { repos = internalFixes.Repos, packages = (await internalFixes.InventoryAsync(refresh)).Values.OrderBy(f => f.Name).ThenBy(f => f.Version) });

    [HttpPut("internal-fixes")]
    public async Task<IActionResult> SaveInternalFixes([FromBody] FixReposBody body)
    {
        internalFixes.SetRepos(body.Repos ?? []);
        orchestrator.ClearCache();
        return Ok(new { repos = internalFixes.Repos, packages = (await internalFixes.InventoryAsync(true)).Values.OrderBy(f => f.Name).ThenBy(f => f.Version) });
    }
    public record ApiKeyBody(string? Name);

    /// <summary>Clés d'API des agents (sans la clé elle-même).</summary>
    [HttpGet("api-keys")]
    public IActionResult ApiKeys() => Ok(apiKeys.List());

    /// <summary>Crée une clé d'API : la clé n'est renvoyée qu'une fois.</summary>
    [HttpPost("api-keys")]
    public IActionResult CreateApiKey([FromBody] ApiKeyBody body)
    {
        if (string.IsNullOrWhiteSpace(body.Name)) return BadRequest(new { error = "Nom requis (ex. agent sécurité)." });
        var (rec, key) = apiKeys.Create(body.Name, User.FindFirstValue(ClaimTypes.Email) ?? "?");
        return Ok(new { rec.Id, rec.Name, rec.Prefix, rec.CreatedAt, key });
    }

    [HttpDelete("api-keys/{id}")]
    public IActionResult RevokeApiKey(string id) => apiKeys.Revoke(id) ? Ok(new { ok = true }) : NotFound(new { error = "Clé inconnue." });

    /// <summary>Tous les dépôts des sources, avec leur état actif / inactif et le dernier commit connu (dernier scan complet).</summary>
    [HttpGet("repos")]
    public async Task<IActionResult> Repos()
    {
        var lastCommit = (fullScan.LastSnapshot?.Repos ?? [])
            .ToDictionary(r => r.Id, r => r.Branches.Where(b => b.Exists && b.LastCommitDate != null).Select(b => b.LastCommitDate).Max());
        var inactive = repoSettings.Inactive;
        var lists = await Task.WhenAll(sources.Select(async s => (s, repos: await s.GetRepositoriesAsync())));
        var live = lists.SelectMany(x => x.repos.Select(r => (r.Id, r.Name, Project: r.Project?.Name ?? "", Source: x.s.Label)));
        // + dépôts connus du dernier scan complet : la liste reste utilisable si une source ne répond pas
        var known = (fullScan.LastSnapshot?.Repos ?? []).Select(r => (r.Id, r.Name, r.Project, Source: r.SourceLabel));
        return Ok(live.Concat(known).DistinctBy(r => r.Id).Select(r => new
        {
            id = r.Id, name = r.Name, project = r.Project, source = r.Source,
            active = !inactive.Contains(r.Id),
            lastCommit = lastCommit.GetValueOrDefault(r.Id),
        }).OrderBy(r => r.source).ThenBy(r => r.name, StringComparer.OrdinalIgnoreCase));
    }

    [HttpPut("repos")]
    public IActionResult SaveRepos([FromBody] ReposBody body)
    {
        repoSettings.SetInactive(body.Inactive ?? []);
        orchestrator.ClearCache();
        return Ok(new { inactive = repoSettings.Inactive.Count });
    }

    [HttpGet("users")]
    public IActionResult ListUsers() => Ok(users.List());

    [HttpPut("users")]
    public IActionResult Upsert([FromBody] UserBody body)
    {
        if (users.IsEnvAdmin(body.Email ?? "")) return BadRequest(new { error = "Administrateur déclaré par ADMIN_EMAILS : non modifiable ici." });
        try { return Ok(users.Upsert(body.Email ?? "", body.Role ?? "user")); }
        catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
    }

    [HttpDelete("users/{email}")]
    public IActionResult Delete(string email)
    {
        if (users.IsEnvAdmin(email)) return BadRequest(new { error = "Administrateur déclaré par ADMIN_EMAILS : non supprimable ici." });
        if (string.Equals(UserStore.Normalize(email), User.FindFirstValue(ClaimTypes.Email), StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { error = "Vous ne pouvez pas supprimer votre propre compte." });
        return users.Delete(email) ? Ok(new { ok = true }) : NotFound(new { error = "Utilisateur inconnu." });
    }

    [HttpGet("config")]
    public IActionResult Config() => Ok(new
    {
        mailTransport = mail.Transport == "smtp" ? $"smtp ({mail.SmtpAuthMode})" : mail.Transport,
        mailConfigured = mail.IsConfigured,
        mailFrom = mail.FromAddress,
        allowedDomains = auth.Value.DomainList,
        alertRecipients = schedule.Value.AlertEmailList,
        scheduleHours = schedule.Value.ScanHours,
        vulnerabilityProvider = vulns.Provider,
    });

    [HttpPost("test-mail")]
    public async Task<IActionResult> TestMail([FromBody] TestMailBody body)
    {
        var to = string.IsNullOrWhiteSpace(body.To) ? User.FindFirstValue(ClaimTypes.Email)! : UserStore.Normalize(body.To);
        if (!UserStore.IsValid(to)) return BadRequest(new { error = "Adresse e-mail invalide." });
        try
        {
            var via = await mail.SendAsync(to, "RePulse : e-mail de test",
                "Bonjour,\n\nCet e-mail de test confirme que RePulse peut envoyer les codes de connexion et les alertes.\n");
            return Ok(new { ok = true, via });
        }
        catch (Exception ex) { return StatusCode(502, new { error = ex.Message }); }
    }

    [HttpPost("scan")]
    public IActionResult Scan() => fullScan.TryStartManual()
        ? Accepted(new { started = true })
        : Conflict(new { error = "Un scan complet est déjà en cours." });
}
