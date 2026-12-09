using Microsoft.AspNetCore.HttpOverrides;
using Repulse.Api.Models;
using Repulse.Api.Options;
using Repulse.Api.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();

builder.Services.Configure<ScanOptions>(builder.Configuration.GetSection("Scan"));
builder.Services.Configure<GitHubOptions>(builder.Configuration.GetSection("GitHub"));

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

builder.Services.AddSingleton<FrameworkCheckService>();
builder.Services.AddSingleton<VulnerabilityService>();
builder.Services.AddSingleton<ScanOrchestrator>();

var app = builder.Build();

app.UseForwardedHeaders();
app.UseCors();
app.MapControllers();

// Liveness : le process répond.
app.MapGet("/health", () => Results.Ok(new { status = "healthy", time = DateTime.UtcNow }));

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
});

app.Run();
