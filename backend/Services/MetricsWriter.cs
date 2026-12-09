using System.Globalization;
using System.Text;

namespace Repulse.Api.Services;

/// <summary>Exposition Prometheus (format texte 0.0.4) du dernier scan complet, pour Grafana.</summary>
public static class MetricsWriter
{
    public static string Render(FullScanSnapshot? snap, IEnumerable<AzureDevOpsService> sources, bool scanRunning)
    {
        var sb = new StringBuilder();
        void Help(string name, string help, string type = "gauge")
        {
            sb.Append("# HELP ").Append(name).Append(' ').AppendLine(help);
            sb.Append("# TYPE ").Append(name).Append(' ').AppendLine(type);
        }
        void Line(string name, double value, params (string K, string V)[] labels)
        {
            sb.Append(name);
            if (labels.Length > 0)
                sb.Append('{').AppendJoin(',', labels.Select(l => $"{l.K}=\"{Escape(l.V)}\"")).Append('}');
            sb.Append(' ').AppendLine(value.ToString(CultureInfo.InvariantCulture));
        }

        Help("repulse_source_up", "1 si la source Azure DevOps a répondu au dernier listage de dépôts");
        foreach (var s in sources) Line("repulse_source_up", s.LastError == null ? 1 : 0, ("source", s.Label));

        Help("repulse_full_scan_running", "1 si un scan complet est en cours");
        Line("repulse_full_scan_running", scanRunning ? 1 : 0);

        if (snap == null) return sb.ToString();

        Help("repulse_last_full_scan_timestamp_seconds", "Date du dernier scan complet (epoch)");
        Line("repulse_last_full_scan_timestamp_seconds", new DateTimeOffset(DateTime.SpecifyKind(snap.ScannedAt, DateTimeKind.Utc)).ToUnixTimeSeconds());

        Help("repulse_repositories", "Nombre de dépôts scannés");
        foreach (var g in snap.Repos.GroupBy(r => r.SourceLabel)) Line("repulse_repositories", g.Count(), ("source", g.Key));

        Help("repulse_vulnerabilities", "Vulnérabilités par dépôt, branche et sévérité");
        Help("repulse_frameworks_outdated", "Frameworks obsolètes par dépôt et branche");
        Help("repulse_branch_last_commit_timestamp_seconds", "Date du dernier commit de la branche (epoch)");
        foreach (var r in snap.Repos)
            foreach (var b in r.Branches.Where(b => b.Exists))
            {
                (string, string)[] l = [("source", r.SourceLabel), ("project", r.Project), ("repo", r.Name), ("branch", b.Name)];
                foreach (var (sev, n) in new[] { ("critical", b.Vulnerabilities.Critical), ("high", b.Vulnerabilities.High), ("moderate", b.Vulnerabilities.Moderate), ("low", b.Vulnerabilities.Low) })
                    Line("repulse_vulnerabilities", n, [.. l, ("severity", sev)]);
                Line("repulse_frameworks_outdated", b.Frameworks.Count(f => f.Status is "outdated" or "major-outdated"), l);
                if (b.LastCommitDate is { } d)
                    Line("repulse_branch_last_commit_timestamp_seconds", new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Utc)).ToUnixTimeSeconds(), l);
            }
        return sb.ToString();
    }

    private static string Escape(string v) => v.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");
}
