using Repulse.Api.Models;
using Repulse.Api.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
        policy.WithOrigins(builder.Configuration["AllowedOrigins"]?.Split(',') ?? ["http://localhost:4200"])
              .AllowAnyHeader()
              .AllowAnyMethod());
});

// Instanciate one AzureDevOpsService per source defined in config
builder.Services.AddSingleton<IEnumerable<AzureDevOpsService>>(sp =>
{
    var config  = sp.GetRequiredService<IConfiguration>();
    var logger  = sp.GetRequiredService<ILogger<AzureDevOpsService>>();
    var sources = config.GetSection("AzureDevOpsSources").Get<List<AzureDevOpsSourceConfig>>() ?? [];
    return sources.Select(src => new AzureDevOpsService(src, logger)).ToList();
});

builder.Services.AddSingleton<FrameworkCheckService>();
builder.Services.AddSingleton<VulnerabilityService>();
builder.Services.AddSingleton<ScanOrchestrator>();

var app = builder.Build();

app.UseCors();
app.MapControllers();

app.MapGet("/health", () => Results.Ok(new { status = "healthy", time = DateTime.UtcNow }));

app.Run();
