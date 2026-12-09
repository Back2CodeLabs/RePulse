using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Repulse.Api.Models;
using Repulse.Api.Options;

namespace Repulse.Api.Services;

public class HistoryEntry
{
    public DateTime ScannedAt { get; set; }
    public string Trigger { get; set; } = "scheduled"; // scheduled | manual
    public int RepoCount { get; set; }
    public int Critical { get; set; }
    public int High { get; set; }
    public int Moderate { get; set; }
    public int Low { get; set; }
    public int OutdatedFrameworks { get; set; }
    public double DurationSeconds { get; set; }
    public int NewAlerts { get; set; }
    public int EolFrameworks { get; set; }
    public int EndingSoonFrameworks { get; set; }
    /// <summary>Même décompte, par dépôt (vide avant la 1.4.0) : évolution dépôt par dépôt.</summary>
    public List<RepoSummary> ByRepo { get; set; } = [];
    /// <summary>Même décompte, par source (vide pour les scans antérieurs à la 1.2.0).</summary>
    public List<SourceSummary> BySource { get; set; } = [];
}

public class SourceSummary
{
    public string Source { get; set; } = "";
    public int RepoCount { get; set; }
    public int Critical { get; set; }
    public int High { get; set; }
    public int Moderate { get; set; }
    public int Low { get; set; }
    public int OutdatedFrameworks { get; set; }
    public int EolFrameworks { get; set; }
    public int EndingSoonFrameworks { get; set; }
}

public class RepoSummary : SourceSummary
{
    public string RepoId { get; set; } = "";
    public string Name { get; set; } = "";
}

public class FullScanSnapshot
{
    public DateTime ScannedAt { get; set; }
    public List<RepoScanResult> Repos { get; set; } = [];
}

/// <summary>
/// Scan complet de tous les dépôts : planifié (Schedule:ScanHours) ou lancé par un administrateur.
/// Chaque scan ajoute une ligne à l'historique (data/history.json), remplace le dernier instantané
/// (data/last-full-scan.json, source de /metrics) et envoie UNE alerte groupée si de nouvelles
/// vulnérabilités (sévérité ≥ AlertMinSeverity) apparaissent sur les branches surveillées.
/// Le tout premier scan sert de référence : pas d'alerte, pour ne pas inonder la boîte.
/// </summary>
public class FullScanService(
    ScanOrchestrator orchestrator,
    RepoSettingsService repoSettings,
    MailService mail,
    IOptions<ScheduleOptions> schedule,
    IOptions<AppOptions> app,
    ILogger<FullScanService> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly SemaphoreSlim _running = new(1, 1);
    private readonly Lock _fileLock = new();
    private string HistoryPath => Path.Combine(app.Value.DataDir, "history.json");
    private string SnapshotPath => Path.Combine(app.Value.DataDir, "last-full-scan.json");
    /// <summary>Scans complets archivés (un fichier .json.gz par scan), conservés SnapshotDays jours.</summary>
    private string ScansDir => Path.Combine(app.Value.DataDir, "scans");
    public static string StampOf(DateTime d) => d.ToUniversalTime().ToString("yyyyMMddHHmmss");

    public bool IsRunning => _running.CurrentCount == 0;
    public FullScanSnapshot? LastSnapshot { get; private set; }

    /// <summary>Dernier scan complet limité aux dépôts actifs (désactiver un dépôt le retire des écrans sans attendre un nouveau scan).</summary>
    public FullScanSnapshot? ActiveSnapshot => LastSnapshot is not { } s ? null : new FullScanSnapshot
    {
        ScannedAt = s.ScannedAt,
        Repos = [.. s.Repos.Where(r => repoSettings.IsActive(r.Id))],
    };

    public override Task StartAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(app.Value.DataDir);
        try
        {
            if (File.Exists(SnapshotPath))
                LastSnapshot = JsonSerializer.Deserialize<FullScanSnapshot>(File.ReadAllText(SnapshotPath), Json);
        }
        catch (Exception ex) { logger.LogWarning(ex, "Dernier instantané illisible, ignoré"); }
        return base.StartAsync(ct);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var hours = schedule.Value.ScanHours;
        if (hours <= 0) { logger.LogInformation("Scan planifié désactivé (Schedule:ScanHours = 0)"); return; }
        var interval = TimeSpan.FromHours(hours);

        // Premier passage : 2 min après le démarrage, ou plus tard si un scan récent existe déjà
        var due = LastSnapshot != null ? LastSnapshot.ScannedAt + interval - DateTime.UtcNow : TimeSpan.Zero;
        var delay = due > TimeSpan.FromMinutes(2) ? due : TimeSpan.FromMinutes(2);
        logger.LogInformation("Scan planifié toutes les {Hours} h, prochain dans {Delay:g}", hours, delay);

        try
        {
            await Task.Delay(delay, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunAsync("scheduled", stoppingToken);
                await Task.Delay(interval, stoppingToken);
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Lance un scan complet en arrière-plan. false si un scan est déjà en cours.</summary>
    public bool TryStartManual()
    {
        if (IsRunning) return false;
        _ = Task.Run(() => RunAsync("manual", CancellationToken.None));
        return true;
    }

    private async Task RunAsync(string trigger, CancellationToken ct)
    {
        if (!await _running.WaitAsync(0, ct)) return;
        var started = DateTime.UtcNow;
        try
        {
            logger.LogInformation("Scan complet ({Trigger}) démarré", trigger);
            var repos = await orchestrator.GetScanResultsAsync(forceRefresh: true);
            var snapshot = new FullScanSnapshot { ScannedAt = DateTime.UtcNow, Repos = repos };

            var newVulns = LastSnapshot != null ? NewAlertableVulns(LastSnapshot, snapshot) : [];
            var entry = Summarize(snapshot, trigger, DateTime.UtcNow - started, newVulns.Count);

            lock (_fileLock)
            {
                WriteAtomic(SnapshotPath, JsonSerializer.Serialize(snapshot, Json));
                Archive(snapshot);
                var history = ReadHistory();
                history.Add(entry);
                history.RemoveAll(h => h.ScannedAt < DateTime.UtcNow.AddDays(-Math.Max(1, schedule.Value.HistoryDays)));
                WriteAtomic(HistoryPath, JsonSerializer.Serialize(history, Json));
            }
            LastSnapshot = snapshot;
            logger.LogInformation("Scan complet terminé : {Repos} dépôts, {Crit} critiques, {High} élevées, {New} nouvelle(s) alerte(s), {Sec:0} s",
                entry.RepoCount, entry.Critical, entry.High, entry.NewAlerts, entry.DurationSeconds);

            if (newVulns.Count > 0) await SendAlertAsync(newVulns, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Scan complet ({Trigger}) en échec", trigger);
        }
        finally { _running.Release(); }
    }

    private void Archive(FullScanSnapshot snapshot)
    {
        try
        {
            Directory.CreateDirectory(ScansDir);
            var path = Path.Combine(ScansDir, StampOf(snapshot.ScannedAt) + ".json.gz");
            using (var fs = File.Create(path + ".tmp"))
            using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionLevel.SmallestSize))
                JsonSerializer.Serialize(gz, snapshot, Json);
            File.Move(path + ".tmp", path, overwrite: true);
            var limit = DateTime.UtcNow.AddDays(-Math.Max(1, schedule.Value.SnapshotDays));
            foreach (var old in Directory.GetFiles(ScansDir, "*.json.gz").Where(f => File.GetLastWriteTimeUtc(f) < limit))
                File.Delete(old);
        }
        catch (Exception ex) { logger.LogWarning(ex, "Archivage du scan impossible"); }
    }

    /// <summary>Scan archivé (stamp = yyyyMMddHHmmss UTC). null si absent ou purgé.</summary>
    public FullScanSnapshot? LoadArchived(string stamp)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(stamp, "^[0-9]{14}$")) return null;
        var path = Path.Combine(ScansDir, stamp + ".json.gz");
        if (!File.Exists(path)) return null;
        using var fs = File.OpenRead(path);
        using var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionMode.Decompress);
        return JsonSerializer.Deserialize<FullScanSnapshot>(gz, Json);
    }

    public HashSet<string> ArchivedStamps() =>
        Directory.Exists(ScansDir)
            ? [.. Directory.GetFiles(ScansDir, "*.json.gz").Select(f => Path.GetFileName(f)[..14])]
            : [];

    /// <summary>Évolution d'un dépôt : une ligne par scan complet où il figure.</summary>
    public List<object> RepoSeries(string repoId, int days)
    {
        lock (_fileLock)
            return [.. ReadHistory()
                .Where(h => h.ScannedAt >= DateTime.UtcNow.AddDays(-days))
                .OrderBy(h => h.ScannedAt)
                .SelectMany(h => h.ByRepo.Where(r => r.RepoId == repoId).Select(r => (object)new
                {
                    h.ScannedAt, r.Critical, r.High, r.Moderate, r.Low, r.OutdatedFrameworks, r.EolFrameworks, r.EndingSoonFrameworks,
                }))];
    }

    public List<HistoryEntry> GetHistory(int days)
    {
        lock (_fileLock)
            return [.. ReadHistory().Where(h => h.ScannedAt >= DateTime.UtcNow.AddDays(-days)).OrderBy(h => h.ScannedAt)];
    }

    private List<HistoryEntry> ReadHistory()
    {
        try { return File.Exists(HistoryPath) ? JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(HistoryPath), Json) ?? [] : []; }
        catch (Exception ex) { logger.LogWarning(ex, "Historique illisible, réinitialisé"); return []; }
    }

    private static void WriteAtomic(string path, string content)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }

    private static T Count<T>(string source, IReadOnlyCollection<RepoScanResult> repos) where T : SourceSummary, new()
    {
        var branches = repos.SelectMany(r => r.Branches).Where(b => b.Exists).ToList();
        // Frameworks dédoublonnés par dépôt (le même Angular sur develop et master ne compte qu'une fois)
        var fw = repos.SelectMany(r => r.Branches.Where(b => b.Exists).SelectMany(b => b.Frameworks)
                     .DistinctBy(f => $"{f.Name}|{f.CurrentVersion}")).ToList();
        return new T
        {
            EolFrameworks = fw.Count(f => f.SupportStatus == "eol"),
            EndingSoonFrameworks = fw.Count(f => f.SupportStatus == "ending-soon"),
            Source = source,
            RepoCount = repos.Count,
            Critical = branches.Sum(b => b.Vulnerabilities.Critical),
            High = branches.Sum(b => b.Vulnerabilities.High),
            Moderate = branches.Sum(b => b.Vulnerabilities.Moderate),
            Low = branches.Sum(b => b.Vulnerabilities.Low),
            OutdatedFrameworks = branches.Sum(b => b.Frameworks.Count(f => f.Status is "outdated" or "major-outdated")),
        };
    }

    /// <summary>Dernier scan complet, résumé dépôt par dépôt (pour l'écran Historique).</summary>
    public object? LastScanSummary() => ActiveSnapshot is not { } snap ? null : new
    {
        snap.ScannedAt,
        sources = snap.Repos.GroupBy(r => r.SourceLabel).OrderBy(g => g.Key).Select(g => new
        {
            summary = Count<SourceSummary>(g.Key, [.. g]),
            repos = g.OrderBy(r => r.Project).ThenBy(r => r.Name).Select(r => new
            {
                r.Id, r.Name, r.Project, r.WebUrl,
                counts = Count<SourceSummary>(g.Key, [r]),
                branches = r.Branches.Where(b => b.Exists).Select(b => b.Name),
            }),
        }),
    };

    private static HistoryEntry Summarize(FullScanSnapshot s, string trigger, TimeSpan duration, int newAlerts)
    {
        var branches = s.Repos.SelectMany(r => r.Branches).Where(b => b.Exists).ToList();
        return new HistoryEntry
        {
            BySource = [.. s.Repos.GroupBy(r => r.SourceLabel).OrderBy(g => g.Key).Select(g => Count<SourceSummary>(g.Key, [.. g]))],
            ByRepo = [.. s.Repos.Select(r => { var c = Count<RepoSummary>(r.SourceLabel, [r]); c.RepoId = r.Id; c.Name = r.Name; return c; })],
            EolFrameworks = s.Repos.Sum(r => Count<SourceSummary>("", [r]).EolFrameworks),
            EndingSoonFrameworks = s.Repos.Sum(r => Count<SourceSummary>("", [r]).EndingSoonFrameworks),
            ScannedAt = s.ScannedAt,
            Trigger = trigger,
            RepoCount = s.Repos.Count,
            Critical = branches.Sum(b => b.Vulnerabilities.Critical),
            High = branches.Sum(b => b.Vulnerabilities.High),
            Moderate = branches.Sum(b => b.Vulnerabilities.Moderate),
            Low = branches.Sum(b => b.Vulnerabilities.Low),
            OutdatedFrameworks = branches.Sum(b => b.Frameworks.Count(f => f.Status is "outdated" or "major-outdated")),
            DurationSeconds = Math.Round(duration.TotalSeconds, 1),
            NewAlerts = newAlerts,
        };
    }

    public record AlertItem(string Source, string Repo, string Branch, VulnerablePackage Vuln, string WebUrl);

    private List<AlertItem> NewAlertableVulns(FullScanSnapshot before, FullScanSnapshot after)
    {
        var branches = schedule.Value.AlertBranchList;
        var maxRank = VulnerabilityService.SeverityRank(schedule.Value.AlertMinSeverity.ToLowerInvariant());

        IEnumerable<AlertItem> Items(FullScanSnapshot s) =>
            from r in s.Repos
            from b in r.Branches
            where b.Exists && branches.Contains(b.Name, StringComparer.OrdinalIgnoreCase)
            from v in b.Vulnerabilities.Packages
            where VulnerabilityService.SeverityRank(v.Severity) <= maxRank
            select new AlertItem(r.SourceLabel, r.Name, b.Name, v, r.WebUrl);

        static string Key(AlertItem i) => $"{i.Source}|{i.Repo}|{i.Branch}|{i.Vuln.Ecosystem}|{i.Vuln.Name}|{(i.Vuln.Id != "" ? i.Vuln.Id : i.Vuln.Title)}".ToLowerInvariant();

        // Un dépôt absent du scan précédent (nouveau, ou source en erreur) ne déclenche pas d'alerte : référence.
        var knownRepos = before.Repos.Select(r => $"{r.SourceLabel}|{r.Name}".ToLowerInvariant()).ToHashSet();
        var previous = Items(before).Select(Key).ToHashSet();
        return Items(after)
            .Where(i => knownRepos.Contains($"{i.Source}|{i.Repo}".ToLowerInvariant()) && !previous.Contains(Key(i)))
            .GroupBy(Key).Select(g => g.First()).ToList();
    }

    private async Task SendAlertAsync(List<AlertItem> items, CancellationToken ct)
    {
        var to = schedule.Value.AlertEmailList;
        if (to.Count == 0) { logger.LogInformation("{Count} nouvelle(s) vulnérabilité(s), aucun destinataire d'alerte (ALERT_EMAILS)", items.Count); return; }
        if (!mail.IsConfigured) { logger.LogWarning("{Count} nouvelle(s) vulnérabilité(s), envoi d'alerte impossible : e-mail non configuré", items.Count); return; }

        var crit = items.Count(i => i.Vuln.Severity == "critical");
        var sb = new StringBuilder();
        sb.AppendLine($"RePulse a détecté {items.Count} nouvelle(s) vulnérabilité(s) depuis le scan précédent :");
        sb.AppendLine();
        foreach (var repo in items.GroupBy(i => $"{i.Source} / {i.Repo} ({i.Branch})"))
        {
            sb.AppendLine(repo.Key);
            sb.AppendLine(repo.First().WebUrl);
            foreach (var i in repo.OrderBy(i => VulnerabilityService.SeverityRank(i.Vuln.Severity)))
            {
                var v = i.Vuln;
                var cve = v.Aliases.Count > 0 ? $" [{string.Join(", ", v.Aliases)}]" : "";
                var fix = string.IsNullOrEmpty(v.FixedIn) ? "" : $" → corrigé en {v.FixedIn}";
                var trans = v.Direct ? "" : " (transitive)";
                sb.AppendLine($"  - {v.Severity.ToUpperInvariant()} {v.Ecosystem} {v.Name}@{v.InstalledVersion}{trans}{fix}");
                sb.AppendLine($"    {v.Title}{cve}");
                sb.AppendLine($"    {v.Url}");
            }
            sb.AppendLine();
        }
        var subject = crit > 0
            ? $"[RePulse] {crit} vulnérabilité(s) critique(s) nouvelle(s), {items.Count} au total"
            : $"[RePulse] {items.Count} nouvelle(s) vulnérabilité(s)";
        try
        {
            await mail.SendAsync(to, subject, sb.ToString(), ct);
            logger.LogInformation("Alerte envoyée à {Count} destinataire(s)", to.Count);
        }
        catch (Exception ex) { logger.LogError("Envoi de l'alerte impossible : {Error}", ex.Message); }
    }
}
