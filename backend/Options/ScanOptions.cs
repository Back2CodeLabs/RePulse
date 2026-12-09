namespace Repulse.Api.Options;

/// <summary>Réglages du scan (section "Scan" de la configuration).</summary>
public class ScanOptions
{
    // Les listes sont des chaînes séparées par des virgules : le binder .NET AJOUTE les éléments d'un tableau
    // de config à ceux d'une List initialisée, et une variable d'environnement (Scan__Branches=main,develop)
    // est plus simple à écrire qu'un tableau indexé.

    /// <summary>Branches analysées pour chaque dépôt, séparées par des virgules (les absentes sont signalées).</summary>
    public string Branches { get; set; } = "develop,staging,master,main";

    /// <summary>Durée de validité du cache des résultats de scan, en minutes.</summary>
    public int CacheMinutes { get; set; } = 15;

    /// <summary>Nombre maximal d'appels simultanés vers une même source Azure DevOps.</summary>
    public int MaxConcurrentRequestsPerSource { get; set; } = 8;

    /// <summary>
    /// Fragments de chemin (insensibles à la casse) : un .csproj dont le chemin contient l'un d'eux
    /// est ignoré (séparés par des virgules) (projets de test, imports legacy…). Si tous les .csproj sont exclus, le premier est gardé.
    /// </summary>
    public string CsprojExcludePatterns { get; set; } = "test";

    public IReadOnlyList<string> BranchList => Split(Branches);
    public IReadOnlyList<string> CsprojExcludeList => Split(CsprojExcludePatterns);

    private static List<string> Split(string value) =>
        value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
             .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

/// <summary>Accès à l'API GitHub Advisory (section "GitHub").</summary>
public class GitHubOptions
{
    /// <summary>
    /// Jeton GitHub optionnel (aucun scope requis). Sans jeton l'API est limitée à 60 requêtes/heure,
    /// ce qui est vite atteint sur un scan NuGet ; avec jeton : 5 000/heure.
    /// </summary>
    public string Token { get; set; } = "";
}
