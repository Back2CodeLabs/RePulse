using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Repulse.Api.Models;
using Repulse.Api.Options;

namespace Repulse.Api.Services;

/// <summary>
/// Scores CVSS v4 : leur calcul exige la table officielle de FIRST, on reprend donc le score publié par
/// GitHub Advisory (api.github.com/advisories/{GHSA}). Cache disque (data/cvss-scores.json) : chaque avis
/// n'est demandé qu'une fois. Quota GitHub : 60 req/h sans jeton, 5 000 avec GITHUB_TOKEN ; quota épuisé →
/// score laissé vide (sévérité et vecteur restent affichés), complété aux scans suivants.
/// </summary>
public class CvssScoreCache
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly ConcurrentDictionary<string, double> _scores;
    private readonly string _path;
    private readonly IHttpClientFactory _http;
    private readonly IOptions<GitHubOptions> _gh;
    private readonly ILogger<CvssScoreCache> _logger;
    private readonly SemaphoreSlim _throttle = new(3, 3);
    private readonly Lock _saveLock = new();
    private DateTime _blockedUntil = DateTime.MinValue;

    public CvssScoreCache(IOptions<AppOptions> app, IHttpClientFactory http, IOptions<GitHubOptions> gh, ILogger<CvssScoreCache> logger)
    {
        _http = http; _gh = gh; _logger = logger;
        _path = Path.Combine(app.Value.DataDir, "cvss-scores.json");
        try
        {
            _scores = File.Exists(_path)
                ? new(JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(_path), Json) ?? [])
                : new();
        }
        catch (Exception ex) { logger.LogWarning(ex, "cvss-scores.json illisible, ignoré"); _scores = new(); }
    }

    /// <summary>Complète le score des avis qui n'ont qu'un vecteur CVSS v4.</summary>
    public async Task FillAsync(IEnumerable<VulnerablePackage> vulns)
    {
        var missing = vulns.Where(v => v.Score == null && v.CvssVector.StartsWith("CVSS:4") && v.Id.StartsWith("GHSA-")).ToList();
        if (missing.Count == 0) return;

        var toFetch = missing.Select(v => v.Id).Distinct().Where(id => !_scores.ContainsKey(id)).ToList();
        var added = 0;
        await Task.WhenAll(toFetch.Select(async id =>
        {
            if (DateTime.UtcNow < _blockedUntil) return;
            await _throttle.WaitAsync();
            try
            {
                if (DateTime.UtcNow < _blockedUntil) return;
                var client = _http.CreateClient("advisories");
                using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/advisories/{id}");
                req.Headers.UserAgent.ParseAdd("RePulse");
                req.Headers.Accept.ParseAdd("application/vnd.github+json");
                if (!string.IsNullOrWhiteSpace(_gh.Value.Token)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _gh.Value.Token);
                using var resp = await client.SendAsync(req);
                if ((int)resp.StatusCode is 403 or 429)
                {
                    var reset = resp.Headers.TryGetValues("x-ratelimit-reset", out var r) && long.TryParse(r.FirstOrDefault(), out var epoch)
                        ? DateTimeOffset.FromUnixTimeSeconds(epoch).UtcDateTime : DateTime.UtcNow.AddMinutes(15);
                    _blockedUntil = reset;
                    _logger.LogInformation("Quota GitHub épuisé pour les scores CVSS v4 (jusqu'à {Reset:HH:mm} UTC) : GITHUB_TOKEN recommandé", reset);
                    return;
                }
                if (!resp.IsSuccessStatusCode) return;
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                if (doc.RootElement.TryGetProperty("cvss_severities", out var cs)
                    && cs.TryGetProperty("cvss_v4", out var v4) && v4.TryGetProperty("score", out var sc)
                    && sc.ValueKind == JsonValueKind.Number && sc.GetDouble() > 0)
                {
                    _scores[id] = sc.GetDouble();
                    Interlocked.Increment(ref added);
                }
            }
            catch (Exception ex) { _logger.LogDebug(ex, "Score CVSS v4 de {Id} indisponible", id); }
            finally { _throttle.Release(); }
        }));

        if (added > 0)
            lock (_saveLock)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                    File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(_scores.ToDictionary(), Json));
                    File.Move(_path + ".tmp", _path, overwrite: true);
                }
                catch (Exception ex) { _logger.LogWarning(ex, "Écriture de cvss-scores.json impossible"); }
            }

        foreach (var v in missing)
            if (_scores.TryGetValue(v.Id, out var s)) v.Score = s;
    }
}
