using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Repulse.Api.Auth;

/// <summary>
/// Authentification des agents par clé d'API : « Authorization: Bearer rp_… » ou « X-Api-Key: rp_… ».
/// Le principal porte le rôle « agent » : pas d'accès aux routes d'administration (politique admin = e-mail admin).
/// </summary>
public class ApiKeyAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, ApiKeyStore store)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "ApiKey";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? key = Request.Headers["X-Api-Key"].FirstOrDefault();
        var auth = Request.Headers.Authorization.ToString();
        if (key == null && auth.StartsWith("Bearer rp_", StringComparison.Ordinal)) key = auth["Bearer ".Length..].Trim();
        if (key == null) return Task.FromResult(AuthenticateResult.NoResult());

        var rec = store.Validate(key);
        if (rec == null) return Task.FromResult(AuthenticateResult.Fail("Clé d'API invalide ou révoquée"));
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, $"agent:{rec.Name}"),
            new Claim(ClaimTypes.Role, "agent"),
            new Claim("api_key_id", rec.Id),
        ], SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = 401;
        return Task.CompletedTask;
    }
}
