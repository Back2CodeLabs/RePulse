using System.Collections.Concurrent;
using System.Text.Json;
using Repulse.Api.Models;

namespace Repulse.Api.Services;

/// <summary>
/// Dates de fin de support des frameworks, d'après endoflife.date (API publique, sans clé).
/// Complète un FrameworkCheck avec le cycle installé, sa fin de support, le dernier cycle et sa fin de support,
/// et un statut : eol (hors support) | ending-soon (moins de 6 mois) | supported | unknown.
/// </summary>
public class EolService(IHttpClientFactory httpFactory, ILogger<EolService> logger)
{
    private static readonly ConcurrentDictionary<string, (List<EolCycle> Cycles, DateTime At)> Cache = new();
    public static readonly TimeSpan SoonWindow = TimeSpan.FromDays(183);

    private static string? Product(FrameworkCheck f) => f.Name switch
    {
        "Angular" => "angular",
        ".NET" or ".NET Core" => "dotnet",
        ".NET Framework" => "dotnetfx",
        "React" => "react",
        "Vue" => "vue",
        "Node.js" => "nodejs",
        _ => null,
    };

    public async Task EnrichAsync(IEnumerable<FrameworkCheck> checks)
    {
        foreach (var f in checks)
        {
            var product = Product(f);
            if (product == null) continue;
            var cycles = await GetCyclesAsync(product);
            if (cycles.Count == 0) continue;

            var current = Match(cycles, f.CurrentVersion);
            var latest = cycles[0];
            f.LatestCycle = latest.Cycle;
            f.LatestEol = latest.Eol;
            f.LatestEolKnown = latest.EolKnown;
            if (current == null) { f.SupportStatus = "unknown"; continue; }

            f.CurrentCycle = current.Cycle;
            f.CurrentEol = current.Eol;
            f.CurrentEolKnown = current.EolKnown;
            f.CurrentSupportEnd = current.Support;
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            f.SupportStatus = current.Eol is { } eol
                ? eol <= today ? "eol" : eol <= today.AddDays((int)SoonWindow.TotalDays) ? "ending-soon" : "supported"
                : current.EolKnown ? "eol" : "supported"; // eol=true sans date : hors support ; eol=false : pas de fin annoncée
        }
    }

    /// <summary>Cycle correspondant à une version : "22.2.4" → "22", "3.1" → "3.1", "4.7.2" → "4.7.2".</summary>
    private static EolCycle? Match(List<EolCycle> cycles, string version)
    {
        var parts = version.Split('.', StringSplitOptions.RemoveEmptyEntries);
        for (var n = parts.Length; n >= 1; n--)
        {
            var c = string.Join('.', parts.Take(n));
            var hit = cycles.FirstOrDefault(x => x.Cycle == c);
            if (hit != null) return hit;
        }
        return null;
    }

    private async Task<List<EolCycle>> GetCyclesAsync(string product)
    {
        if (Cache.TryGetValue(product, out var c) && DateTime.UtcNow - c.At < TimeSpan.FromHours(12)) return c.Cycles;
        try
        {
            var http = httpFactory.CreateClient("eol");
            http.Timeout = TimeSpan.FromSeconds(20);
            using var doc = JsonDocument.Parse(await http.GetStringAsync($"https://endoflife.date/api/{product}.json"));
            var list = doc.RootElement.EnumerateArray().Select(e => new EolCycle
            {
                Cycle = e.GetProperty("cycle").ToString(),
                Eol = DateOf(e, "eol"),
                EolKnown = e.TryGetProperty("eol", out var v) && (v.ValueKind == JsonValueKind.String || v.ValueKind == JsonValueKind.True),
                Support = DateOf(e, "support"),
            }).ToList();
            Cache[product] = (list, DateTime.UtcNow);
            return list;
        }
        catch (Exception ex)
        {
            logger.LogWarning("endoflife.date indisponible pour {Product} : {Error}", product, ex.Message);
            return c.Cycles ?? [];
        }
    }

    private static DateOnly? DateOf(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String && DateOnly.TryParse(v.GetString(), out var d) ? d : null;

    private class EolCycle
    {
        public string Cycle { get; set; } = "";
        public DateOnly? Eol { get; set; }
        public bool EolKnown { get; set; }
        public DateOnly? Support { get; set; }
    }
}
