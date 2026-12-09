using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Repulse.Api.Models;

namespace Repulse.Api.Services;

public partial class FrameworkCheckService(ILogger<FrameworkCheckService> logger, EolService eol)
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    // Accédé en parallèle par tous les scans de branches : doit être thread-safe.
    private static readonly ConcurrentDictionary<string, (string Version, DateTime FetchedAt)> VersionCache = new();

    public async Task<List<FrameworkCheck>> CheckFrameworksAsync(string? packageJson, IEnumerable<string> csprojContents)
    {
        var checks = new List<FrameworkCheck>();

        if (!string.IsNullOrWhiteSpace(packageJson))
            checks.AddRange(await CheckNpmFrameworksAsync(packageJson));

        // Aggregate .NET version from all csprojs (deduplicate by version)
        var dotnetChecks = new Dictionary<string, FrameworkCheck>();
        foreach (var csproj in csprojContents)
        {
            if (string.IsNullOrWhiteSpace(csproj)) continue;
            foreach (var check in await CheckDotnetFrameworkAsync(csproj))
            {
                var key = $"{check.Name}:{check.CurrentVersion}";
                dotnetChecks.TryAdd(key, check);
            }
        }
        checks.AddRange(dotnetChecks.Values);

        await eol.EnrichAsync(checks);
        return checks;
    }

    private async Task<List<FrameworkCheck>> CheckNpmFrameworksAsync(string packageJson)
    {
        var checks = new List<FrameworkCheck>();
        try
        {
            using var doc = JsonDocument.Parse(packageJson);
            var root = doc.RootElement;
            var deps = MergeDependencies(root);

            if (deps.TryGetValue("@angular/core", out var angularVersion))
            {
                var current = CleanVersion(angularVersion);
                var latest = await GetNpmLatestVersion("@angular/core");
                checks.Add(BuildCheck("Angular", "angular", current, latest));
            }

            // Detect other major frameworks
            if (deps.TryGetValue("react", out var reactVersion))
            {
                var latest = await GetNpmLatestVersion("react");
                checks.Add(BuildCheck("React", "react", CleanVersion(reactVersion), latest));
            }

            // Node.js : version minimale déclarée dans engines.node (">=20", "^22.11.0", "20.x")
            if (root.TryGetProperty("engines", out var engines) && engines.TryGetProperty("node", out var nodeEl)
                && System.Text.RegularExpressions.Regex.Match(nodeEl.GetString() ?? "", @"(\d+)(\.\d+)?") is { Success: true } nm)
            {
                var latestNode = await GetNpmLatestVersion("node");
                checks.Add(BuildCheck("Node.js", "node", nm.Value, latestNode));
            }

            if (deps.TryGetValue("vue", out var vueVersion))
            {
                var latest = await GetNpmLatestVersion("vue");
                checks.Add(BuildCheck("Vue", "vue", CleanVersion(vueVersion), latest));
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to parse package.json for framework check");
        }
        return checks;
    }

    private async Task<List<FrameworkCheck>> CheckDotnetFrameworkAsync(string csprojContent)
    {
        var checks = new List<FrameworkCheck>();
        try
        {
            // <TargetFramework>net8.0</TargetFramework> ou <TargetFrameworks>net8.0;net48</TargetFrameworks>
            var single  = SingleTfmRegex().Match(csprojContent);
            var multi   = MultiTfmRegex().Match(csprojContent);

            var tfms = new List<string>();
            if (multi.Success)
                tfms.AddRange(multi.Groups[1].Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            else if (single.Success)
                tfms.Add(single.Groups[1].Value.Trim());

            var latest = await GetLatestDotnetVersion();
            var latestMajor = int.TryParse(latest.Split('.')[0], out var lm) ? lm : 0;

            foreach (var tfm in tfms.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var check = ClassifyTfm(tfm, latest, latestMajor);
                if (check != null) checks.Add(check);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to parse .csproj for framework check");
        }
        return checks;
    }

    // net10.0 → "10.0" (avant : "1", à cause d'un TrimEnd('0')), net8.0-windows → "8.0",
    // netcoreapp3.1 → .NET Core 3.1, net48 / net472 → .NET Framework, netstandard2.0 → ignoré (bibliothèque).
    public static FrameworkCheck? ClassifyTfm(string tfm, string latest, int latestMajor)
    {
        var modern = ModernTfmRegex().Match(tfm);
        if (modern.Success)
        {
            var major = int.Parse(modern.Groups[2].Value);
            var current = $"{major}.{modern.Groups[3].Value}";
            var name = modern.Groups[1].Success ? ".NET Core" : ".NET";
            var status = (latestMajor - major) switch
            {
                <= 0 => "up-to-date",
                1    => "outdated",
                _    => "major-outdated"
            };
            return new FrameworkCheck { Name = name, Type = "dotnet", CurrentVersion = current, LatestVersion = latest, IsUpToDate = status == "up-to-date", Status = status };
        }

        var legacy = LegacyFrameworkTfmRegex().Match(tfm);
        if (legacy.Success)
        {
            var current = string.Join('.', legacy.Groups[1].Value.ToCharArray());
            return new FrameworkCheck { Name = ".NET Framework", Type = "dotnet", CurrentVersion = current, LatestVersion = latest, IsUpToDate = false, Status = "major-outdated" };
        }

        return null; // netstandard*, TFM inconnu
    }

    private static FrameworkCheck BuildCheck(string name, string type, string current, string latest)
    {
        if (string.IsNullOrEmpty(latest))
            return new FrameworkCheck { Name = name, Type = type, CurrentVersion = current, LatestVersion = "?", IsUpToDate = true, Status = "unknown" };

        var (curMajor, curMinor) = ParseVersion(current);
        var (latMajor, latMinor) = ParseVersion(latest);

        string status;
        bool upToDate;
        if (curMajor < latMajor - 1)      { status = "major-outdated"; upToDate = false; }
        else if (curMajor < latMajor)      { status = "outdated";       upToDate = false; }
        else if (curMinor < latMinor)      { status = "outdated";       upToDate = false; }
        else                               { status = "up-to-date";     upToDate = true;  }

        return new FrameworkCheck { Name = name, Type = type, CurrentVersion = current, LatestVersion = latest, IsUpToDate = upToDate, Status = status };
    }

    private async Task<string> GetNpmLatestVersion(string packageName)
    {
        var key = $"npm:{packageName}";
        if (VersionCache.TryGetValue(key, out var cached) && DateTime.UtcNow - cached.FetchedAt < TimeSpan.FromHours(1))
            return cached.Version;

        try
        {
            var encoded = Uri.EscapeDataString(packageName);
            var json = await Http.GetStringAsync($"https://registry.npmjs.org/{encoded}/latest");
            using var doc = JsonDocument.Parse(json);
            var version = doc.RootElement.GetProperty("version").GetString() ?? "";
            VersionCache[key] = (version, DateTime.UtcNow);
            logger.LogDebug("Latest npm version for {Package}: {Version}", packageName, version);
            return version;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not fetch latest npm version for {Package}", packageName);
            return "";
        }
    }

    private async Task<string> GetLatestDotnetVersion()
    {
        const string key = "dotnet:latest";
        if (VersionCache.TryGetValue(key, out var cached) && DateTime.UtcNow - cached.FetchedAt < TimeSpan.FromHours(1))
            return cached.Version;

        try
        {
            var json = await Http.GetStringAsync("https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json");
            using var doc = JsonDocument.Parse(json);
            var latest = doc.RootElement.GetProperty("releases-index").EnumerateArray()
                .Where(r => r.TryGetProperty("support-phase", out var sp) && sp.GetString() == "active")
                .Select(r => r.TryGetProperty("channel-version", out var cv) ? cv.GetString() ?? "0" : "0")
                .OrderByDescending(v => double.TryParse(v, System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0)
                .FirstOrDefault() ?? "8";

            VersionCache[key] = (latest, DateTime.UtcNow);
            logger.LogDebug("Latest .NET version: {Version}", latest);
            return latest;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not fetch latest .NET version, defaulting to 8");
            return "8";
        }
    }

    private static Dictionary<string, string> MergeDependencies(JsonElement root)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in new[] { "dependencies", "devDependencies", "peerDependencies" })
        {
            if (root.TryGetProperty(prop, out var deps))
                foreach (var dep in deps.EnumerateObject())
                    result.TryAdd(dep.Name, dep.Value.GetString() ?? "");
        }
        return result;
    }

    private static string CleanVersion(string v) => v.TrimStart('^', '~', '>', '=', ' ');

    private static (int Major, int Minor) ParseVersion(string v)
    {
        var parts = v.TrimStart('^', '~').Split('.');
        return (
            int.TryParse(parts.ElementAtOrDefault(0), out var m) ? m : 0,
            int.TryParse(parts.ElementAtOrDefault(1), out var mi) ? mi : 0
        );
    }

    [GeneratedRegex(@"<TargetFramework>\s*([^<]+?)\s*</TargetFramework>", RegexOptions.IgnoreCase)]
    private static partial Regex SingleTfmRegex();

    [GeneratedRegex(@"<TargetFrameworks>\s*([^<]+?)\s*</TargetFrameworks>", RegexOptions.IgnoreCase)]
    private static partial Regex MultiTfmRegex();

    // net5.0+ (suffixe de plateforme éventuel : net8.0-windows) et netcoreappX.Y
    [GeneratedRegex(@"^net(coreapp)?(\d+)\.(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex ModernTfmRegex();

    // .NET Framework : net45, net472, net48…
    [GeneratedRegex(@"^net(\d{2,3})$", RegexOptions.IgnoreCase)]
    private static partial Regex LegacyFrameworkTfmRegex();
}
