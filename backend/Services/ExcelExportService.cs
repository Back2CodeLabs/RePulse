using ClosedXML.Excel;
using Repulse.Api.Models;

namespace Repulse.Api.Services;

/// <summary>
/// Export Excel exhaustif d'un scan, pour post-traitement : un onglet par type d'information,
/// une ligne par élément, valeurs brutes (aucune formule), filtres automatiques et en-têtes figés.
/// Toutes les feuilles commencent par Source / Projet / Dépôt / Branche pour pouvoir les croiser.
/// </summary>
public static class ExcelExportService
{
    private static readonly string[] Key = ["Source", "Projet", "Dépôt", "Branche"];

    public static byte[] Build(IReadOnlyList<RepoScanResult> repos, DateTime scannedAt, string scope)
    {
        using var wb = new XLWorkbook();
        var ordered = repos.OrderBy(r => r.SourceLabel).ThenBy(r => r.Project).ThenBy(r => r.Name).ToList();
        var rows = (from r in ordered from b in r.Branches.OrderBy(b => BranchOrder(b.Name)) select (r, b)).ToList();

        // --- Synthèse : une ligne par dépôt et par branche
        Sheet(wb, "Synthèse",
            [.. Key, "Branche présente", "Dernier commit", "Date du commit", "Auteur", "Message", "Fichiers",
             "Paquets analysés", "Vulnérabilités", "Critiques", "Élevées", "Modérées", "Faibles", "Info",
             "Corrigées en interne", "Frameworks hors support", "Erreurs", "URL du dépôt"],
            rows.Select(x => Row(x.r, x.b,
                x.b.Exists ? "oui" : "non", Short(x.b.LastCommitId), x.b.LastCommitDate?.ToLocalTime(), x.b.LastCommitAuthor,
                OneLine(x.b.LastCommitMessage), x.b.Diagnostics.TotalFilesFound, x.b.Diagnostics.Packages.Count,
                x.b.Vulnerabilities.Total, x.b.Vulnerabilities.Critical, x.b.Vulnerabilities.High, x.b.Vulnerabilities.Moderate,
                x.b.Vulnerabilities.Low, x.b.Vulnerabilities.Info,
                x.b.Vulnerabilities.InternallyFixed.Count,
                x.b.Frameworks.Count(f => f.SupportStatus == "eol"),
                x.b.Diagnostics.Errors.Count, Link(x.r.WebUrl))));

        // --- Vulnérabilités : une ligne par avis et par branche (corrigées en interne en fin de liste, hors compteurs)
        Sheet(wb, "Vulnérabilités",
            [.. Key, "Statut", "Écosystème", "Paquet", "Version installée", "Dépendance", "Sévérité", "Score CVSS", "Vecteur CVSS", "Avis", "CVE", "Titre",
             "Publié le", "Corrigé en", "Fichiers", "Correctif interne", "Lien"],
            from x in rows
            from v in x.b.Vulnerabilities.Packages.OrderBy(v => VulnerabilityService.SeverityRank(v.Severity)).ThenByDescending(v => v.Score ?? -1).ThenBy(v => v.Name)
                      .Concat(x.b.Vulnerabilities.InternallyFixed)
            select Row(x.r, x.b, v.InternalFix switch { "fixed" => "corrigé en interne", "check" => "à vérifier (correctif interne antérieur)", _ => "vulnérable" },
                       v.Ecosystem, v.Name, v.InstalledVersion, v.Direct ? "directe" : "transitive",
                       SeverityFr(v.Severity), v.Score, v.CvssVector, v.Id, string.Join(", ", v.Aliases), v.Title, v.Published?.ToLocalTime().Date,
                       v.FixedIn, string.Join(", ", v.Files), v.InternalFixNote, Link(v.Url)));

        // --- Frameworks
        Sheet(wb, "Frameworks",
            [.. Key, "Framework", "Type", "Version actuelle", "Cycle", "Fin de support", "Support", "Dernière version", "Fin de support (dernière)", "À jour"],
            from x in rows
            from f in x.b.Frameworks
            select Row(x.r, x.b, f.Name, f.Type, f.CurrentVersion, f.CurrentCycle, EolText(f.CurrentEol, f.CurrentEolKnown), SupportFr(f.SupportStatus),
                       f.LatestCycle ?? f.LatestVersion, EolText(f.LatestEol, f.LatestEolKnown), f.IsUpToDate ? "oui" : "non"));

        // --- Paquets : inventaire complet (transitifs compris quand package-lock.json existe)
        Sheet(wb, "Paquets",
            [.. Key, "Écosystème", "Paquet", "Version", "Dépendance", "Vulnérable", "Pire sévérité"],
            from x in rows
            from p in x.b.Diagnostics.Packages
            let hits = x.b.Vulnerabilities.Packages.Where(v => v.Ecosystem == p.Ecosystem
                         && v.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase) && v.InstalledVersion == p.Version).ToList()
            select Row(x.r, x.b, p.Ecosystem, p.Name, p.Version, p.Direct ? "directe" : "transitive",
                       hits.Count > 0 ? "oui" : "non",
                       hits.Count > 0 ? SeverityFr(hits.MinBy(h => VulnerabilityService.SeverityRank(h.Severity))!.Severity) : ""));

        // --- Fichiers analysés
        Sheet(wb, "Fichiers analysés",
            [.. Key, "Type", "Chemin"],
            from x in rows
            from f in Files(x.b.Diagnostics)
            select Row(x.r, x.b, f.Type, f.Path));

        // --- Erreurs / limites du scan
        Sheet(wb, "Erreurs",
            [.. Key, "Message"],
            from x in rows
            from e in x.b.Diagnostics.Errors.Distinct()
            select Row(x.r, x.b, e));

        // --- Informations
        var info = wb.Worksheets.Add("Informations");
        object?[][] meta =
        [
            ["Export RePulse", ""],
            ["Périmètre", scope],
            ["Date du scan", scannedAt.ToLocalTime()],
            ["Date de l'export", DateTime.Now],
            ["Sources", string.Join(", ", ordered.Select(r => r.SourceLabel).Distinct())],
            ["Dépôts", ordered.Count],
            ["Branches analysées", rows.Count(x => x.b.Exists)],
        ];
        for (var i = 0; i < meta.Length; i++)
        {
            info.Cell(i + 1, 1).Value = XLCellValue.FromObject(meta[i][0]);
            info.Cell(i + 1, 2).Value = XLCellValue.FromObject(meta[i][1]);
            if (meta[i][1] is DateTime) info.Cell(i + 1, 2).Style.DateFormat.Format = "dd/mm/yyyy hh:mm";
        }
        info.Cell(1, 1).Style.Font.Bold = true;
        info.Cell(1, 1).Style.Font.FontSize = 14;
        info.Column(1).Style.Font.Bold = true;
        info.Columns().AdjustToContents();

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static object?[] Row(RepoScanResult r, BranchScanResult b, params object?[] rest) =>
        [r.SourceLabel, r.Project, r.Name, b.Name, .. rest];

    private static void Sheet(XLWorkbook wb, string name, string[] headers, IEnumerable<object?[]> data)
    {
        var ws = wb.Worksheets.Add(name);
        for (var c = 0; c < headers.Length; c++) ws.Cell(1, c + 1).Value = headers[c];

        var row = 2;
        foreach (var values in data)
        {
            for (var c = 0; c < values.Length; c++)
            {
                var cell = ws.Cell(row, c + 1);
                switch (values[c])
                {
                    case null: break;
                    case DateTime d: cell.Value = d; cell.Style.DateFormat.Format = "dd/mm/yyyy hh:mm"; break;
                    case Uri u: cell.Value = u.ToString(); cell.SetHyperlink(new XLHyperlink(u)); break;
                    case int n: cell.Value = n; break;
                    case double dbl: cell.Value = dbl; cell.Style.NumberFormat.Format = "0.0"; break;
                    case string s: cell.Value = Truncate(s); break;
                    default: cell.Value = values[c]!.ToString(); break;
                }
            }
            row++;
        }

        var range = ws.Range(1, 1, Math.Max(row - 1, 1), headers.Length);
        if (row > 2)
        {
            var table = range.CreateTable(Safe(name));
            table.Theme = XLTableTheme.TableStyleLight9;
        }
        else
        {
            range.Row(1).Style.Font.Bold = true;
            ws.Cell(2, 1).Value = "(aucune ligne)";
        }
        ws.SheetView.FreezeRows(1);
        ws.Columns().AdjustToContents(1, Math.Min(row, 500), 8, 60);
    }

    private static IEnumerable<(string Type, string Path)> Files(ScanDiagnostics d)
    {
        if (d.PackageJsonPath != null) yield return ("package.json", d.PackageJsonPath);
        if (d.PackageLockPath != null) yield return ("package-lock.json", d.PackageLockPath);
        foreach (var p in d.CsprojPaths) yield return ("csproj", p);
        if (d.PackagesPropsPath != null)
            foreach (var p in d.PackagesPropsPath.Split(", ")) yield return ("Directory.Packages.props", p);
    }

    private static Uri? Link(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u : null;
    private static string? Short(string? sha) => sha is { Length: > 8 } ? sha[..8] : sha;
    private static string? OneLine(string? s) => s?.ReplaceLineEndings(" ").Trim();
    // Excel limite une cellule à 32 767 caractères
    private static string Truncate(string s) => s.Length > 32000 ? s[..32000] + "…" : s;
    private static string Safe(string name) => "T_" + new string(name.Where(c => c < 128 && char.IsLetterOrDigit(c)).ToArray());
    private static int BranchOrder(string b) => b switch { "develop" => 0, "staging" => 1, "master" or "main" => 2, _ => 3 };

    private static string SeverityFr(string s) => s switch
    {
        "critical" => "critique", "high" => "élevée", "moderate" => "modérée", "low" => "faible", "info" => "info", _ => s,
    };

    private static object EolText(DateOnly? d, bool known) => d is { } x ? x.ToDateTime(TimeOnly.MinValue) : known ? "terminé" : "non annoncée";
    private static string SupportFr(string s) => s switch
    {
        "eol" => "hors support", "ending-soon" => "fin < 6 mois", "supported" => "supporté", _ => "inconnu",
    };

    private static string StatusFr(string s) => s switch
    {
        "up-to-date" => "à jour", "outdated" => "obsolète", "major-outdated" => "très obsolète", "unknown" => "inconnu", _ => s,
    };
}
