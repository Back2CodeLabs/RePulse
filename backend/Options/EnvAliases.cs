namespace Repulse.Api.Options;

/// <summary>
/// Variables d'environnement « à plat » :
/// SMTP_HOST, ADMIN_EMAILS… Elles sont traduites vers les clés de configuration .NET.
/// </summary>
public static class EnvAliases
{
    private static readonly Dictionary<string, string> Map = new()
    {
        ["ADMIN_EMAILS"] = "Auth:AdminEmails",
        ["ALLOWED_EMAIL_DOMAINS"] = "Auth:AllowedEmailDomains",
        ["SESSION_HOURS"] = "Auth:SessionHours",
        ["DEV_SHOW_CODE"] = "Auth:DevShowCode",
        ["MAIL_TRANSPORT"] = "Mail:Transport",
        ["SMTP_PROVIDER"] = "Mail:Smtp:Provider",
        ["SMTP_HOST"] = "Mail:Smtp:Host",
        ["SMTP_PORT"] = "Mail:Smtp:Port",
        ["SMTP_SECURE"] = "Mail:Smtp:Secure",
        ["SMTP_STARTTLS"] = "Mail:Smtp:StartTls",
        ["SMTP_USER"] = "Mail:Smtp:User",
        ["SMTP_PASSWORD"] = "Mail:Smtp:Password",
        ["SMTP_FROM"] = "Mail:Smtp:From",
        ["SMTP_TLS_INSECURE"] = "Mail:Smtp:TlsInsecure",
        ["SMTP_OAUTH_TENANT_ID"] = "Mail:Smtp:OAuthTenantId",
        ["SMTP_OAUTH_CLIENT_ID"] = "Mail:Smtp:OAuthClientId",
        ["SMTP_OAUTH_CLIENT_SECRET"] = "Mail:Smtp:OAuthClientSecret",
        ["SMTP_OAUTH_SCOPE"] = "Mail:Smtp:OAuthScope",
        ["SMTP_OAUTH_AUTHORITY"] = "Mail:Smtp:OAuthAuthority",
        ["MANDRILL_API_KEY"] = "Mail:Mandrill:ApiKey",
        ["MANDRILL_FROM_EMAIL"] = "Mail:Mandrill:FromEmail",
        ["MANDRILL_FROM_NAME"] = "Mail:Mandrill:FromName",
        ["MANDRILL_SUBACCOUNT"] = "Mail:Mandrill:Subaccount",
        ["MANDRILL_API_URL"] = "Mail:Mandrill:ApiUrl",
        ["ALERT_EMAILS"] = "Schedule:AlertEmails",
        ["ALERT_BRANCHES"] = "Schedule:AlertBranches",
        ["ALERT_MIN_SEVERITY"] = "Schedule:AlertMinSeverity",
        ["SCAN_SCHEDULE_HOURS"] = "Schedule:ScanHours",
        ["HISTORY_DAYS"] = "Schedule:HistoryDays",
        ["SNAPSHOT_DAYS"] = "Schedule:SnapshotDays",
        ["EOL_API_URL"] = "Eol:ApiUrl",
        ["VULN_PROVIDER"] = "Vulnerabilities:Provider",
        ["GITHUB_TOKEN"] = "GitHub:Token",
        ["SCAN_BRANCHES"] = "Scan:Branches",
        ["DATA_DIR"] = "App:DataDir",
        ["METRICS_TOKEN"] = "App:MetricsToken",
        ["FORWARD_LIMIT"] = "App:ForwardLimit",
    };

    public static IEnumerable<KeyValuePair<string, string?>> FromEnvironment()
    {
        foreach (var (env, key) in Map)
        {
            var v = Environment.GetEnvironmentVariable(env);
            if (!string.IsNullOrEmpty(v)) yield return new(key, v);
        }
    }
}
