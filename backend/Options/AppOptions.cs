namespace Repulse.Api.Options;

/// <summary>Connexion par e-mail + code (section "Auth").</summary>
public class AuthOptions
{
    /// <summary>Administrateurs (séparés par des virgules) : peuvent toujours se connecter et gèrent les utilisateurs.</summary>
    public string AdminEmails { get; set; } = "";
    /// <summary>Domaines dont toute adresse peut se connecter (ex. "example.com,example.org").</summary>
    public string AllowedEmailDomains { get; set; } = "";
    public int SessionHours { get; set; } = 12;
    /// <summary>Développement uniquement : écrit les codes de connexion dans les logs.</summary>
    public bool DevShowCode { get; set; }

    public IReadOnlyList<string> AdminList => ListUtil.Split(AdminEmails, lower: true);
    public IReadOnlyList<string> DomainList => ListUtil.Split(AllowedEmailDomains, lower: true).Select(d => d.TrimStart('@')).ToList();
}

/// <summary>Envoi d'e-mails (section "Mail") : SMTP (Microsoft 365 basic ou OAuth2, ou autre serveur) ou Mandrill.</summary>
public class MailOptions
{
    /// <summary>smtp (défaut) | mandrill</summary>
    public string Transport { get; set; } = "smtp";
    public SmtpOptions Smtp { get; set; } = new();
    public MandrillOptions Mandrill { get; set; } = new();
}

public class SmtpOptions
{
    /// <summary>"microsoft365" pour le préréglage smtp.office365.com:587 STARTTLS.</summary>
    public string Provider { get; set; } = "";
    public string Host { get; set; } = "";
    public int? Port { get; set; }
    /// <summary>TLS direct (port 465).</summary>
    public bool Secure { get; set; }
    public bool StartTls { get; set; } = true;
    public string User { get; set; } = "";
    public string Password { get; set; } = "";
    public string From { get; set; } = "";
    /// <summary>Accepte un certificat SMTP non reconnu (AC interne).</summary>
    public bool TlsInsecure { get; set; }
    public string OAuthTenantId { get; set; } = "";
    public string OAuthClientId { get; set; } = "";
    public string OAuthClientSecret { get; set; } = "";
    public string OAuthScope { get; set; } = "https://outlook.office365.com/.default";
    public string OAuthAuthority { get; set; } = "https://login.microsoftonline.com";

    public bool IsMicrosoft365 =>
        Provider.Equals("microsoft365", StringComparison.OrdinalIgnoreCase)
        || Host.EndsWith("office365.com", StringComparison.OrdinalIgnoreCase);
    public string EffectiveHost => !string.IsNullOrWhiteSpace(Host) ? Host : IsMicrosoft365 ? "smtp.office365.com" : "";
    public int EffectivePort => Port ?? (Secure ? 465 : 587);
    public string EffectiveFrom => !string.IsNullOrWhiteSpace(From) ? From : User;
    public bool UsesOAuth => !string.IsNullOrWhiteSpace(OAuthTenantId) && !string.IsNullOrWhiteSpace(OAuthClientId) && !string.IsNullOrWhiteSpace(OAuthClientSecret);
}

public class MandrillOptions
{
    public string ApiKey { get; set; } = "";
    public string FromEmail { get; set; } = "";
    public string FromName { get; set; } = "RePulse";
    public string Subaccount { get; set; } = "";
    public string ApiUrl { get; set; } = "https://mandrillapp.com/api/1.0";
}

/// <summary>Scan planifié, historique et alertes (section "Schedule").</summary>
public class ScheduleOptions
{
    /// <summary>Intervalle entre deux scans complets, en heures (0 = désactivé).</summary>
    public double ScanHours { get; set; } = 6;
    /// <summary>Destinataires des alertes « nouvelle vulnérabilité » (séparés par des virgules ; vide = pas d'alerte).</summary>
    public string AlertEmails { get; set; } = "";
    /// <summary>Branches surveillées pour les alertes.</summary>
    public string AlertBranches { get; set; } = "master,main";
    /// <summary>Sévérité minimale qui déclenche une alerte : critical | high | moderate | low.</summary>
    public string AlertMinSeverity { get; set; } = "high";
    /// <summary>Durée de conservation de l'historique, en jours.</summary>
    public int HistoryDays { get; set; } = 365;
    /// <summary>Durée de conservation des scans complets archivés (data/scans/*.json.gz).</summary>
    public int SnapshotDays { get; set; } = 90;

    public IReadOnlyList<string> AlertEmailList => ListUtil.Split(AlertEmails, lower: true);
    public IReadOnlyList<string> AlertBranchList => ListUtil.Split(AlertBranches);
}

/// <summary>Source des avis de vulnérabilité (section "Vulnerabilities").</summary>
public class VulnerabilityOptions
{
    /// <summary>osv (défaut : OSV.dev, npm/NuGet/PyPI/Maven, sans quota) | legacy (npm advisories + GitHub Advisory).</summary>
    public string Provider { get; set; } = "osv";
    public bool UseOsv => !Provider.Equals("legacy", StringComparison.OrdinalIgnoreCase);
}

public class AppOptions
{
    /// <summary>Dossier persistant (utilisateurs, clés de session, historique). En Docker : volume /app/data.</summary>
    public string DataDir { get; set; } = "data";
    /// <summary>Jeton Bearer exigé sur /metrics (vide = /metrics ouvert).</summary>
    public string MetricsToken { get; set; } = "";
    /// <summary>Nombre de proxys de confiance devant l'API (nginx = 1 ; Traefik + nginx = 2).</summary>
    public int ForwardLimit { get; set; } = 1;
}

internal static class ListUtil
{
    public static List<string> Split(string? value, bool lower = false) =>
        (value ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(v => lower ? v.ToLowerInvariant() : v)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}
