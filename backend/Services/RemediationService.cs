using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Repulse.Api.Models;
using Repulse.Api.Options;

namespace Repulse.Api.Services;

public record RemediationRequest(string Source, string Project, string RepoId, string Branch, List<string>? VulnKeys);

public class RemediationRecord
{
    public string RepoId { get; set; } = "";
    public string Branch { get; set; } = "";
    public List<string> VulnKeys { get; set; } = [];
    public int WorkItemId { get; set; }
    public string Url { get; set; } = "";
    public string Type { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

/// <summary>
/// Prépare et crée dans Azure DevOps une US de remédiation détaillée pour des failles d'un dépôt :
/// par paquet, version installée, version recommandée, fichiers à modifier, marche à suivre propre à
/// l'écosystème (directe / transitive), avis avec score CVSS ; critères d'acceptation.
/// Les US créées sont mémorisées (data/workitems.json) pour signaler les failles déjà prises en charge.
/// </summary>
public partial class RemediationService(
    ScanOrchestrator orchestrator,
    IEnumerable<AzureDevOpsService> sources,
    IOptions<AppOptions> app,
    ILogger<RemediationService> logger)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly Lock _lock = new();
    private string StorePath => Path.Combine(app.Value.DataDir, "workitems.json");

    /// <summary>Clé stable d'une faille dans une branche : écosystème|paquet|version|avis.</summary>
    public static string Key(VulnerablePackage v) => $"{v.Ecosystem}|{v.Name}|{v.InstalledVersion}|{(v.Id != "" ? v.Id : v.Title)}";

    public AzureDevOpsService Source(string label) =>
        sources.FirstOrDefault(s => s.Label.Equals(label, StringComparison.OrdinalIgnoreCase))
        ?? throw new KeyNotFoundException("Source inconnue.");

    public List<RemediationRecord> Records(string? repoId = null)
    {
        lock (_lock)
        {
            try
            {
                var all = File.Exists(StorePath) ? JsonSerializer.Deserialize<List<RemediationRecord>>(File.ReadAllText(StorePath), Json) ?? [] : [];
                return repoId == null ? all : [.. all.Where(r => r.RepoId == repoId)];
            }
            catch (Exception ex) { logger.LogWarning(ex, "workitems.json illisible"); return []; }
        }
    }

    private void Save(RemediationRecord rec)
    {
        lock (_lock)
        {
            var all = File.Exists(StorePath) ? JsonSerializer.Deserialize<List<RemediationRecord>>(File.ReadAllText(StorePath), Json) ?? [] : [];
            all.Add(rec);
            Directory.CreateDirectory(app.Value.DataDir);
            File.WriteAllText(StorePath + ".tmp", JsonSerializer.Serialize(all, Json));
            File.Move(StorePath + ".tmp", StorePath, overwrite: true);
        }
    }

    public async Task<(RepoScanResult Repo, BranchScanResult Branch, List<VulnerablePackage> Vulns)> ResolveAsync(RemediationRequest req)
    {
        var results = await orchestrator.GetScanResultsAsync(false, req.Source, null, [req.RepoId]);
        var repo = results.FirstOrDefault(r => r.Id == req.RepoId) ?? throw new KeyNotFoundException("Dépôt introuvable dans le scan.");
        var branch = repo.Branches.FirstOrDefault(b => b.Exists && b.Name == req.Branch) ?? throw new KeyNotFoundException("Branche non scannée.");
        var keys = req.VulnKeys?.ToHashSet();
        var vulns = branch.Vulnerabilities.Packages.Where(v => keys == null || keys.Count == 0 || keys.Contains(Key(v))).ToList();
        if (vulns.Count == 0) throw new ArgumentException("Aucune faille sélectionnée.");
        return (repo, branch, vulns);
    }

    public record Draft(string Title, string DescriptionHtml, string AcceptanceHtml, int Priority, string Tags);

    public Draft BuildDraft(RepoScanResult repo, BranchScanResult branch, List<VulnerablePackage> vulns)
    {
        var crit = vulns.Count(v => v.Severity == "critical");
        var high = vulns.Count(v => v.Severity == "high");
        var packages = vulns.GroupBy(v => (v.Ecosystem, v.Name, v.InstalledVersion)).ToList();
        var worst = vulns.MinBy(v => VulnerabilityService.SeverityRank(v.Severity))!.Severity;

        var title = $"[Sécurité] {repo.Name} ({branch.Name}) : corriger {vulns.Count} faille(s)"
                  + (crit > 0 ? $" dont {crit} critique(s)" : high > 0 ? $" dont {high} élevée(s)" : "")
                  + $" — {packages.Count} paquet(s)";
        if (title.Length > 255) title = title[..252] + "…";

        string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        var fileBase = $"{repo.WebUrl}?version=GB{Uri.EscapeDataString(branch.Name)}&path=";
        var sb = new StringBuilder();
        sb.Append($"<p><b>Dépôt :</b> <a href=\"{E(repo.WebUrl)}\">{E(repo.Project)} / {E(repo.Name)}</a> — branche <b>{E(branch.Name)}</b>")
          .Append(branch.LastCommitId != null ? $" (commit {E(branch.LastCommitId)})" : "").Append("</p>");
        sb.Append($"<p>Détecté par <b>RePulse</b> le {DateTime.Now:dd/MM/yyyy HH:mm} : {vulns.Count} faille(s) connue(s) dans {packages.Count} paquet(s)")
          .Append($" — {crit} critique(s), {high} élevée(s), {vulns.Count(v => v.Severity == "moderate")} modérée(s), {vulns.Count(v => v.Severity == "low")} faible(s).</p>");

        // Synthèse
        sb.Append("<table border=\"1\" cellpadding=\"4\" style=\"border-collapse:collapse\"><tr><th>Paquet</th><th>Installé</th><th>Cible recommandée</th><th>Dépendance</th><th>Pire faille</th><th>Score max</th></tr>");
        foreach (var g in packages.OrderBy(g => g.Min(v => VulnerabilityService.SeverityRank(v.Severity))).ThenByDescending(g => g.Max(v => v.Score ?? 0)))
        {
            var target = RecommendedVersion(g.Key.InstalledVersion, g.Select(v => v.FixedIn));
            sb.Append($"<tr><td>{E(g.Key.Name)} <i>({E(g.Key.Ecosystem)})</i></td><td>{E(g.Key.InstalledVersion)}</td><td><b>{E(target ?? "aucune version corrective publiée")}</b></td>")
              .Append($"<td>{(g.Any(v => v.Direct) ? "directe" : "transitive")}</td><td>{SeverityFr(g.Min(v => (VulnerabilityService.SeverityRank(v.Severity), v.Severity)).Severity)}</td>")
              .Append($"<td>{(g.Max(v => v.Score) is { } sc ? sc.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) : "—")}</td></tr>");
        }
        sb.Append("</table>");

        // Détail par paquet
        foreach (var g in packages.OrderBy(g => g.Min(v => VulnerabilityService.SeverityRank(v.Severity))))
        {
            var direct = g.Any(v => v.Direct);
            var target = RecommendedVersion(g.Key.InstalledVersion, g.Select(v => v.FixedIn));
            var files = g.SelectMany(v => v.Files).Distinct().ToList();
            sb.Append($"<h3>{E(g.Key.Name)} {E(g.Key.InstalledVersion)} → {E(target ?? "?")}</h3>");
            sb.Append("<ul>");
            foreach (var v in g.OrderBy(v => VulnerabilityService.SeverityRank(v.Severity)).ThenByDescending(v => v.Score ?? 0))
            {
                var ids = string.Join(", ", v.Aliases.Prepend(v.Id).Where(x => x != "").Distinct());
                sb.Append($"<li><b>{SeverityFr(v.Severity).ToUpperInvariant()}</b>")
                  .Append(v.Score is { } s2 ? $" (CVSS {s2.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)})" : "")
                  .Append($" — <a href=\"{E(v.Url)}\">{E(ids)}</a> : {E(v.Title)}")
                  .Append(string.IsNullOrEmpty(v.FixedIn) ? " — <i>pas de version corrective publiée</i>" : $" — corrigé en {E(v.FixedIn)}").Append("</li>");
            }
            sb.Append("</ul>");
            if (files.Count > 0)
                sb.Append("<p><b>Fichiers concernés :</b> ").Append(string.Join(", ", files.Select(f => $"<a href=\"{E(fileBase + Uri.EscapeDataString(f))}\">{E(f)}</a>"))).Append("</p>");
            sb.Append("<p><b>Marche à suivre :</b> ").Append(Steps(g.Key.Ecosystem, g.Key.Name, target, direct, files)).Append("</p>");
        }

        var acc = new StringBuilder("<ul>");
        acc.Append("<li>Les paquets listés sont montés au moins à la version cible (ou remplacés) dans les fichiers de dépendances et les fichiers de verrouillage.</li>");
        acc.Append("<li>La solution compile et les tests automatisés passent ; pas de régression fonctionnelle constatée en recette.</li>");
        acc.Append($"<li>Un nouveau scan RePulse de la branche <b>{E(branch.Name)}</b> ne remonte plus les avis suivants : {E(string.Join(", ", vulns.Select(v => v.Aliases.FirstOrDefault() ?? v.Id).Distinct()))}.</li>");
        acc.Append("<li>Si une faille ne peut pas être corrigée (pas de version corrective, rupture majeure) : justification et mesure compensatoire documentées dans l'US.</li>");
        acc.Append("</ul>");

        var priority = worst switch { "critical" => 1, "high" => 2, "moderate" => 3, _ => 4 };
        return new Draft(title, sb.ToString(), acc.ToString(), priority, "RePulse; Sécurité");
    }

    public async Task<RemediationRecord> CreateAsync(RemediationRequest req, string type, Draft draft, string user, bool validateOnly)
    {
        var (repo, branch, vulns) = await ResolveAsync(req);
        var src = Source(req.Source);
        var project = repo.Project;
        var fields = await src.GetWorkItemFieldsAsync(project, type);
        var values = new Dictionary<string, string> { ["System.Title"] = draft.Title };
        // Critères d'acceptation : champ dédié s'il existe (Agile / Scrum), sinon ajoutés à la description (Basic)
        if (fields.Contains("Microsoft.VSTS.Common.AcceptanceCriteria"))
        {
            values["System.Description"] = draft.DescriptionHtml;
            values["Microsoft.VSTS.Common.AcceptanceCriteria"] = draft.AcceptanceHtml;
        }
        else values["System.Description"] = draft.DescriptionHtml + "<h3>Critères d'acceptation</h3>" + draft.AcceptanceHtml;
        if (fields.Contains("System.Tags")) values["System.Tags"] = draft.Tags;
        if (fields.Contains("Microsoft.VSTS.Common.Priority")) values["Microsoft.VSTS.Common.Priority"] = draft.Priority.ToString();
        if (fields.Contains("System.History")) values["System.History"] = $"Créée depuis RePulse par {WebUtility.HtmlEncode(user)}.";

        var (id, url) = await src.CreateWorkItemAsync(project, type, values, repo.WebUrl, validateOnly);
        var rec = new RemediationRecord
        {
            RepoId = repo.Id, Branch = branch.Name, VulnKeys = [.. vulns.Select(Key)], WorkItemId = id, Url = url,
            Type = type, CreatedBy = user, CreatedAt = DateTime.UtcNow,
        };
        if (!validateOnly) Save(rec);
        logger.LogInformation("US de remédiation {Mode} : {Type} #{Id} pour {Repo}/{Branch} ({Count} faille(s)) par {User}",
            validateOnly ? "validée (sans création)" : "créée", type, id, repo.Name, branch.Name, vulns.Count, user);
        return rec;
    }

    /// <summary>Type de work item préféré selon le process du projet.</summary>
    public static string? PreferredType(List<string> types) =>
        new[] { "User Story", "Product Backlog Item", "Issue", "Requirement", "Task", "Bug" }.FirstOrDefault(t => types.Contains(t, StringComparer.OrdinalIgnoreCase));

    private static string Steps(string eco, string name, string? target, bool direct, List<string> files)
    {
        var t = target ?? "<version corrigée>";
        string E(string s) => WebUtility.HtmlEncode(s);
        return eco switch
        {
            "npm" when direct => $"dans le dossier du <code>package.json</code>, lancer <code>npm install {E(name)}@{E(t)}</code> (met à jour <code>package.json</code> et <code>package-lock.json</code>), puis rebuild et tests.",
            "npm" => $"dépendance transitive : <code>npm ls {E(name)}</code> pour trouver le paquet parent et le mettre à jour en priorité (<code>npm update</code> / <code>npm audit fix</code>). À défaut, forcer la version dans <code>package.json</code> : <code>\"overrides\": {{ \"{E(name)}\": \"{E(t)}\" }}</code> puis <code>npm install</code> pour régénérer <code>package-lock.json</code>.",
            "NuGet" when files.Any(f => f.EndsWith("Directory.Packages.props", StringComparison.OrdinalIgnoreCase)) =>
                $"mettre à jour <code>&lt;PackageVersion Include=\"{E(name)}\" Version=\"{E(t)}\" /&gt;</code> dans <code>Directory.Packages.props</code>, puis <code>dotnet restore</code>, build et tests.",
            "NuGet" when direct => $"<code>dotnet add package {E(name)} --version {E(t)}</code> dans chaque projet concerné (ou modifier <code>&lt;PackageReference Include=\"{E(name)}\" Version=\"{E(t)}\" /&gt;</code>), puis build et tests.",
            "NuGet" => $"dépendance transitive : mettre à jour le paquet qui l'apporte (<code>dotnet list package --include-transitive</code>), sinon ajouter une référence directe <code>&lt;PackageReference Include=\"{E(name)}\" Version=\"{E(t)}\" /&gt;</code>.",
            "PyPI" => $"dans <code>requirements.txt</code> : <code>{E(name)}=={E(t)}</code>, puis <code>pip install -r requirements.txt</code> et tests.",
            "Maven" => $"dans <code>pom.xml</code>, passer <code>{E(name)}</code> en <code>&lt;version&gt;{E(t)}&lt;/version&gt;</code> (ou via <code>dependencyManagement</code> si transitive), puis <code>mvn verify</code>.",
            _ => $"mettre à jour {E(name)} en {E(t)}.",
        };
    }

    /// <summary>
    /// Version cible : pour chaque avis, la plus petite version corrective supérieure à l'installée (en restant si possible
    /// dans la même version majeure) ; la cible est la plus haute de ces versions, pour couvrir tous les avis.
    /// </summary>
    public static string? RecommendedVersion(string installed, IEnumerable<string> fixedIns)
    {
        var cur = Parse(installed);
        string? best = null; Version? bestV = null;
        foreach (var fixedIn in fixedIns)
        {
            var candidates = fixedIn.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(c => (Text: c, V: Parse(c))).Where(c => c.V != null && (cur == null || c.V > cur)).ToList();
            if (candidates.Count == 0) continue;
            var pick = candidates.Where(c => cur != null && c.V!.Major == cur.Major).OrderBy(c => c.V).FirstOrDefault();
            if (pick.Text == null) pick = candidates.OrderBy(c => c.V).First();
            if (bestV == null || pick.V! > bestV) { best = pick.Text; bestV = pick.V; }
        }
        return best;
    }

    private static Version? Parse(string s)
    {
        var m = VersionRegex().Match(s);
        if (!m.Success) return null;
        return Version.TryParse(m.Groups[2].Success ? m.Value : m.Value + ".0", out var v) ? v : null;
    }

    [GeneratedRegex(@"^\d+(\.\d+)(\.\d+)?(\.\d+)?")]
    private static partial Regex VersionRegex();

    private static string SeverityFr(string s) => s switch
    {
        "critical" => "critique", "high" => "élevée", "moderate" => "modérée", "low" => "faible", _ => s,
    };
}
