using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Repulse.Api.Auth;

namespace Repulse.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController(LoginCodeService codes, UserStore users) : ControllerBase
{
    public record RequestBody(string? Email);
    public record VerifyBody(string? Email, string? Code);

    private string Ip => HttpContext.Connection.RemoteIpAddress?.ToString() ?? "?";
    private ObjectResult TooMany() => StatusCode(429, new { error = "Trop de tentatives, réessayez plus tard." });

    [AllowAnonymous, HttpPost("request")]
    public IActionResult RequestCode([FromBody] RequestBody body) =>
        codes.RequestCode(body.Email, Ip) == LoginCodeService.Result.Limited ? TooMany() : Ok(new { ok = true });

    [AllowAnonymous, HttpPost("verify")]
    public async Task<IActionResult> Verify([FromBody] VerifyBody body)
    {
        var r = codes.Verify(body.Email, body.Code, Ip, out var email);
        if (r == LoginCodeService.Result.Limited) return TooMany();
        if (r != LoginCodeService.Result.Ok) return BadRequest(new { error = "Code invalide ou expiré." });

        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, email), new Claim(ClaimTypes.Email, email)],
            CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
        return Ok(new { ok = true });
    }

    [AllowAnonymous, HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Ok(new { ok = true });
    }

    [HttpGet("me")]
    public IActionResult Me()
    {
        var email = User.FindFirstValue(ClaimTypes.Email)!;
        return Ok(new { email, role = users.RoleOf(email) });
    }
}
