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
    VulnerabilityService vulns,
    IOptions<AuthOptions> auth,
    IOptions<ScheduleOptions> schedule) : ControllerBase
{
    public record UserBody(string? Email, string? Role);
    public record TestMailBody(string? To);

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
