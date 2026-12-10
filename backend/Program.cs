using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Repulse.Api.Auth;
using Repulse.Api.Models;
using Repulse.Api.Options;
using Repulse.Api.Services;

var builder = WebApplication.CreateBuilder(args);
// Variables « à plat » partagées avec les autres outils (SMTP_HOST, ADMIN_EMAILS…)
builder.Configuration.AddInMemoryCollection(EnvAliases.FromEnvironment());

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
// Documentation OpenAPI de l'API (Swagger UI sur /api/swagger, document sur /api/openapi/v1.json)
builder.Services.AddOpenApi("v1", o => o.AddDocumentTransformer((doc, _, _) =>
{
    doc.Info = new() { Title = "RePulse API", Version = "v1",
        Description = "Sécurité (CVE, score CVSS) et obsolescence (fins de support) des dépôts Azure DevOps. "
                    + "Authentification : session (navigateur) ou clé d'API d'agent « Authorization: Bearer rp_… » (Admin → Clés d'API). "
                    + "Agents : POST /api/agent/scan ; serveur MCP : POST /api/mcp." };
    return Task.CompletedTask;
}));
builder.Services.AddHttpClient();

builder.Services.Configure<ScanOptions>(builder.Configuration.GetSection("Scan"));
builder.Services.Configure<GitHubOptions>(builder.Configuration.GetSection("GitHub"));
builder.Services.Configure<AuthOptions>(builder.Configuration.GetSection("Auth"));
builder.Services.Configure<MailOptions>(builder.Configuration.GetSection("Mail"));
builder.Services.Configure<ScheduleOptions>(builder.Configuration.GetSection("Schedule"));
builder.Services.Configure<VulnerabilityOptions>(builder.Configuration.GetSection("Vulnerabilities"));
builder.Services.Configure<AppOptions>(builder.Configuration.GetSection("App"));

var appOptions = builder.Configuration.GetSection("App").Get<AppOptions>() ?? new AppOptions();
var authOptions = builder.Configuration.GetSection("Auth").Get<AuthOptions>() ?? new AuthOptions();
Directory.CreateDirectory(appOptions.DataDir);

// Clés de chiffrement des cookies persistées dans le volume : une session survit au redémarrage du conteneur
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(appOptions.DataDir, "keys")))
    .SetApplicationName("RePulse");

builder.Services.AddSingleton<ApiKeyStore>();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, ApiKeyAuthHandler>(ApiKeyAuthHandler.SchemeName, null)
    .AddCookie(o =>
    {
        o.Cookie.Name = "rp_session";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest; // HTTPS derrière Traefik via X-Forwarded-Proto
        o.ExpireTimeSpan = TimeSpan.FromHours(Math.Max(1, authOptions.SessionHours));
        o.SlidingExpiration = false;
        // API : 401/403 plutôt qu'une redirection vers une page de login serveur
        o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
        o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
        // Accès retiré (utilisateur supprimé, domaine retiré) = session coupée immédiatement
        o.Events.OnValidatePrincipal = ctx =>
        {
            var email = ctx.Principal?.FindFirstValue(ClaimTypes.Email);
            var store = ctx.HttpContext.RequestServices.GetRequiredService<UserStore>();
            if (email == null || !store.MayLogin(email)) ctx.RejectPrincipal();
            return Task.CompletedTask;
        };
    });

builder.Services.AddAuthorization(o =>
{
    // Tout exige une session, sauf ce qui est explicitement [AllowAnonymous] / AllowAnonymous()
    // Session (cookie) ou clé d'API d'agent
    o.FallbackPolicy = new AuthorizationPolicyBuilder(CookieAuthenticationDefaults.AuthenticationScheme, ApiKeyAuthHandler.SchemeName).RequireAuthenticatedUser().Build();
    o.AddPolicy("admin", p => p.RequireAuthenticatedUser().RequireAssertion(ctx =>
    {
        var email = ctx.User.FindFirstValue(ClaimTypes.Email);
        var http = ctx.Resource as HttpContext;
        var store = http?.RequestServices.GetService<UserStore>();
        return email != null && store?.RoleOf(email) == "admin";
    }));
});

// En Docker, le front (nginx) et l'API sont servis sur la même origine : CORS n'est utile qu'en dev (ng serve).
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
        policy.WithOrigins(builder.Configuration["AllowedOrigins"]?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                           ?? ["http://localhost:4200"])
              .AllowAnyHeader()
              .AllowAnyMethod());
});

// Derrière nginx / Traefik : on fait confiance aux en-têtes X-Forwarded-* (réseau Docker interne).
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
    o.ForwardLimit = Math.Max(1, appOptions.ForwardLimit);
});

// Une instance AzureDevOpsService par source déclarée en configuration
builder.Services.AddSingleton<IEnumerable<AzureDevOpsService>>(sp =>
{
    var config  = sp.GetRequiredService<IConfiguration>();
    var logger  = sp.GetRequiredService<ILogger<AzureDevOpsService>>();
    var scan    = config.GetSection("Scan").Get<ScanOptions>() ?? new ScanOptions();
    var sources = config.GetSection("AzureDevOpsSources").Get<List<AzureDevOpsSourceConfig>>() ?? [];

    // On ignore les sources d'exemple / incomplètes au lieu d'aller taper une URL bidon.
    var usable = sources.Where(s => !string.IsNullOrWhiteSpace(s.Organization)
                                 && !string.IsNullOrWhiteSpace(s.PersonalAccessToken)).ToList();
    foreach (var skipped in sources.Except(usable))
        logger.LogWarning("Source Azure DevOps '{Label}' ignorée : Organization ou PersonalAccessToken manquant", skipped.Label);
    if (usable.Count == 0)
        logger.LogWarning("Aucune source Azure DevOps configurée (AzureDevOpsSources) : le dashboard sera vide");

    return usable.Select(src => new AzureDevOpsService(src, logger, scan.MaxConcurrentRequestsPerSource)).ToList();
});

builder.Services.AddSingleton<RepoSettingsService>();
builder.Services.AddSingleton<CvssScoreCache>();
builder.Services.AddSingleton<RemediationService>();
builder.Services.AddSingleton<AgentService>();
builder.Services.AddSingleton<InternalFixService>();
builder.Services.AddSingleton<EolService>();
builder.Services.AddSingleton<FrameworkCheckService>();
builder.Services.AddSingleton<VulnerabilityService>();
builder.Services.AddSingleton<ScanOrchestrator>();
builder.Services.AddSingleton<UserStore>();
builder.Services.AddSingleton<MailService>();
builder.Services.AddSingleton<LoginCodeService>();
builder.Services.AddSingleton<FullScanService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<FullScanService>());

var app = builder.Build();

app.UseForwardedHeaders();
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
// Clé d'API d'agent : lecture (GET) + routes agents / MCP uniquement — jamais d'écriture ailleurs (admin, US, actualisation…)
app.Use(async (ctx, next) =>
{
    if (ctx.User.IsInRole("agent") && !HttpMethods.IsGet(ctx.Request.Method)
        && !ctx.Request.Path.StartsWithSegments("/api/agent") && !ctx.Request.Path.StartsWithSegments("/api/mcp"))
    {
        ctx.Response.StatusCode = 403;
        await ctx.Response.WriteAsJsonAsync(new { error = "Clé d'API : lecture et analyse uniquement." });
        return;
    }
    await next();
});
app.MapControllers();
app.MapOpenApi("/api/openapi/{documentName}.json");
app.UseSwaggerUI(o =>
{
    o.RoutePrefix = "api/swagger";
    o.SwaggerEndpoint("/api/openapi/v1.json", "RePulse API v1");
    o.DocumentTitle = "RePulse API";
});

var startupLog = app.Services.GetRequiredService<ILogger<Program>>();
var mailSvc = app.Services.GetRequiredService<MailService>();
if (authOptions.AdminList.Count == 0)
    startupLog.LogWarning("Aucun administrateur déclaré (ADMIN_EMAILS) : personne ne pourra gérer les utilisateurs");
if (!mailSvc.IsConfigured && !authOptions.DevShowCode)
    startupLog.LogWarning("Aucun transport e-mail configuré (SMTP_* ou MANDRILL_*) : les codes de connexion ne pourront pas être envoyés");
if (mailSvc.IsMicrosoftBasic)
    startupLog.LogWarning("Microsoft 365 en authentification simple (SMTP AUTH Basic) : Microsoft la désactive par défaut fin décembre 2026. Prévoir OAuth (SMTP_OAUTH_*)");

// Liveness : le process répond.
var appVersion = typeof(Program).Assembly
    .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
    .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion.Split('+')[0] ?? "?";
app.MapGet("/health", () => Results.Ok(new { status = "healthy", version = appVersion, time = DateTime.UtcNow })).AllowAnonymous();
app.MapGet("/api/version", () => Results.Ok(new { version = appVersion })).AllowAnonymous();

// Readiness / supervision : chaque source Azure DevOps répond-elle avec son PAT ? (503 si l'une échoue)
app.MapGet("/health/sources", async (IEnumerable<AzureDevOpsService> sources) =>
{
    var checks = await Task.WhenAll(sources.Select(async s =>
    {
        var repos = await s.GetRepositoriesAsync();
        return new { source = s.Label, ok = s.LastError == null, repositories = repos.Count, error = s.LastError };
    }));
    var healthy = checks.Length > 0 && checks.All(c => c.ok);
    return Results.Json(new { status = healthy ? "healthy" : "unhealthy", sources = checks },
                        statusCode: healthy ? 200 : 503);
}).AllowAnonymous();

// Prometheus / Grafana : dernier scan complet. Protégé par METRICS_TOKEN (Bearer) s'il est défini.
app.MapGet("/metrics", (HttpContext ctx, FullScanService full, IEnumerable<AzureDevOpsService> sources) =>
{
    var token = appOptions.MetricsToken;
    if (!string.IsNullOrEmpty(token) && ctx.Request.Headers.Authorization.ToString() != $"Bearer {token}")
        return Results.Unauthorized();
    return Results.Text(MetricsWriter.Render(full.ActiveSnapshot, sources, full.IsRunning), "text/plain; version=0.0.4; charset=utf-8");
}).AllowAnonymous();

app.Run();
