namespace Repulse.Api.Models;

public class RepoScanResult
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Project { get; set; } = "";
    public string SourceLabel { get; set; } = "";
    public string WebUrl { get; set; } = "";
    public List<BranchScanResult> Branches { get; set; } = [];
    public DateTime ScannedAt { get; set; } = DateTime.UtcNow;
}

public class BranchScanResult
{
    public string Name { get; set; } = "";
    public bool Exists { get; set; }
    public string? LastCommitId { get; set; }
    public string? LastCommitMessage { get; set; }
    public DateTime? LastCommitDate { get; set; }
    public string? LastCommitAuthor { get; set; }
    public List<FrameworkCheck> Frameworks { get; set; } = [];
    public VulnerabilityReport Vulnerabilities { get; set; } = new();
    public ScanDiagnostics Diagnostics { get; set; } = new();
}

public class ScanDiagnostics
{
    public int TotalFilesFound { get; set; }
    public string? PackageJsonPath { get; set; }
    public List<string> CsprojPaths { get; set; } = [];
    public List<string> NpmPackages { get; set; } = [];
    public List<string> NugetPackages { get; set; } = [];
    public string? PackageLockPath { get; set; }
    public string? PackagesPropsPath { get; set; }
    /// <summary>Autres écosystèmes (PyPI / Maven) : "eco:nom@version".</summary>
    public List<string> OtherPackages { get; set; } = [];
    /// <summary>Liste exhaustive des paquets analysés (transitifs compris). Exclue des réponses du tableau de bord, servie par l'export Excel.</summary>
    public List<PackageEntry> Packages { get; set; } = [];
    public List<string> Errors { get; set; } = [];
}

public class PackageEntry
{
    public string Ecosystem { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public bool Direct { get; set; } = true;
}

public class FrameworkCheck
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = ""; // "angular" | "dotnet" | "node"
    public string CurrentVersion { get; set; } = "";
    public string LatestVersion { get; set; } = "";
    public bool IsUpToDate { get; set; }
    public string Status { get; set; } = "unknown"; // "up-to-date" | "outdated" | "major-outdated" | "unknown"

    // Fin de support (endoflife.date)
    public string? CurrentCycle { get; set; }
    /// <summary>Fin de support du cycle installé (null : pas de date annoncée).</summary>
    public DateOnly? CurrentEol { get; set; }
    /// <summary>true si une fin de support est annoncée (avec ou sans date).</summary>
    public bool CurrentEolKnown { get; set; }
    /// <summary>Fin du support actif (correctifs non sécurité), quand le produit la distingue.</summary>
    public DateOnly? CurrentSupportEnd { get; set; }
    public string? LatestCycle { get; set; }
    public DateOnly? LatestEol { get; set; }
    public bool LatestEolKnown { get; set; }
    /// <summary>eol | ending-soon (moins de 6 mois) | supported | unknown</summary>
    public string SupportStatus { get; set; } = "unknown";
}

public class VulnerabilityReport
{
    public int Total { get; set; }
    public int Critical { get; set; }
    public int High { get; set; }
    public int Moderate { get; set; }
    public int Low { get; set; }
    public int Info { get; set; }
    public List<VulnerablePackage> Packages { get; set; } = [];
    /// <summary>Failles neutralisées par un correctif interne (même paquet / même version servis par le flux privé) : hors compteurs.</summary>
    public List<VulnerablePackage> InternallyFixed { get; set; } = [];
    /// <summary>Paquets qui n'ont pas pu être vérifiés (quota GitHub, réseau…) : le rapport est alors incomplet.</summary>
    public List<string> Errors { get; set; } = [];
}

public class VulnerablePackage
{
    /// <summary>Identifiant de l'avis (GHSA-…, PYSEC-…, n° npm).</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>npm | NuGet | PyPI | Maven</summary>
    public string Ecosystem { get; set; } = "";
    /// <summary>false = dépendance transitive (connue grâce à package-lock.json).</summary>
    public bool Direct { get; set; } = true;
    /// <summary>Identifiants CVE associés.</summary>
    public List<string> Aliases { get; set; } = [];
    public string InstalledVersion { get; set; } = "";
    public string Severity { get; set; } = "";
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public string FixedIn { get; set; } = "";
    /// <summary>Fichiers du dépôt qui déclarent ce paquet (package-lock.json, .csproj, Directory.Packages.props…).</summary>
    public List<string> Files { get; set; } = [];
    /// <summary>Score CVSS de base (0-10), null si inconnu.</summary>
    public double? Score { get; set; }
    /// <summary>Vecteur CVSS publié avec l'avis (CVSS:3.x/… ou CVSS:4.0/…).</summary>
    public string CvssVector { get; set; } = "";
    /// <summary>Date de publication de l'avis (OSV), null si inconnue.</summary>
    public DateTime? Published { get; set; }
    /// <summary>Correctif interne (dépôt de paquets corrigés) : null | fixed | check (avis publié après le correctif).</summary>
    public string? InternalFix { get; set; }
    /// <summary>Où se trouve le correctif interne et remarque éventuelle (flux privé non déclaré…).</summary>
    public string? InternalFixNote { get; set; }

    /// <summary>Copie propre à une branche (les avis en cache sont partagés entre dépôts).</summary>
    public VulnerablePackage Copy() => (VulnerablePackage)MemberwiseClone();
}

public class AzureDevOpsSourceConfig
{
    public string Label { get; set; } = "";
    public string Organization { get; set; } = "";
    public string Project { get; set; } = "";
    public string PersonalAccessToken { get; set; } = "";
    public string ServerUrl { get; set; } = "";
    public bool IgnoreSslErrors { get; set; }
}
