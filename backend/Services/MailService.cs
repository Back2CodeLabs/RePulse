using System.Net.Http.Json;
using System.Text.Json;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;
using Repulse.Api.Options;

namespace Repulse.Api.Services;

/// <summary>
/// Envoi d'e-mails : SMTP (Microsoft 365 en authentification simple ou
/// OAuth2 XOAUTH2 « client credentials », ou tout autre serveur) ou Mandrill (API HTTPS).
/// </summary>
public class MailService(IOptionsMonitor<MailOptions> options, IHttpClientFactory httpFactory, ILogger<MailService> logger)
{
    private MailOptions Opt => options.CurrentValue;
    public string Transport => Opt.Transport.Equals("mandrill", StringComparison.OrdinalIgnoreCase) ? "mandrill" : "smtp";

    public bool IsConfigured => Transport == "mandrill"
        ? !string.IsNullOrWhiteSpace(Opt.Mandrill.ApiKey) && !string.IsNullOrWhiteSpace(MandrillFrom)
        : !string.IsNullOrWhiteSpace(Opt.Smtp.EffectiveHost) && !string.IsNullOrWhiteSpace(Opt.Smtp.EffectiveFrom);

    public string FromAddress => Transport == "mandrill" ? MandrillFrom : Opt.Smtp.EffectiveFrom;
    public string SmtpAuthMode => Opt.Smtp.UsesOAuth ? "oauth" : string.IsNullOrWhiteSpace(Opt.Smtp.User) ? "none" : "basic";
    public bool IsMicrosoftBasic => Transport == "smtp" && Opt.Smtp.IsMicrosoft365 && SmtpAuthMode == "basic";

    private string MandrillFrom => !string.IsNullOrWhiteSpace(Opt.Mandrill.FromEmail) ? Opt.Mandrill.FromEmail
        : MailboxAddress.TryParse(Opt.Smtp.From, out var a) ? a.Address : "";

    public async Task<string> SendAsync(string to, string subject, string text, CancellationToken ct = default) =>
        await SendAsync([to], subject, text, ct);

    public async Task<string> SendAsync(IReadOnlyCollection<string> to, string subject, string text, CancellationToken ct = default)
    {
        if (!IsConfigured)
            throw new InvalidOperationException(Transport == "mandrill"
                ? "Mandrill non configuré (MANDRILL_API_KEY / MANDRILL_FROM_EMAIL)"
                : "SMTP non configuré (SMTP_HOST / SMTP_FROM)");
        if (Transport == "mandrill") await SendMandrillAsync(to, subject, text, ct);
        else await SendSmtpAsync(to, subject, text, ct);
        return Transport;
    }

    // ---------- SMTP ----------
    private async Task SendSmtpAsync(IReadOnlyCollection<string> to, string subject, string text, CancellationToken ct)
    {
        var s = Opt.Smtp;
        var msg = new MimeMessage();
        msg.From.Add(MailboxAddress.Parse(s.EffectiveFrom));
        foreach (var t in to) msg.To.Add(MailboxAddress.Parse(t));
        msg.Subject = subject;
        msg.Body = new TextPart("plain") { Text = text };

        using var client = new SmtpClient { Timeout = 20000 };
        if (s.TlsInsecure) client.ServerCertificateValidationCallback = (_, _, _, _) => true;
        var socketOpt = s.Secure ? SecureSocketOptions.SslOnConnect
                      : s.StartTls ? SecureSocketOptions.StartTlsWhenAvailable : SecureSocketOptions.None;
        try
        {
            await client.ConnectAsync(s.EffectiveHost, s.EffectivePort, socketOpt, ct);
            if (s.UsesOAuth)
                await client.AuthenticateAsync(new SaslMechanismOAuth2(s.User, await GetAccessTokenAsync(s, ct)), ct);
            else if (!string.IsNullOrWhiteSpace(s.User))
                await client.AuthenticateAsync(s.User, s.Password, ct);
            await client.SendAsync(new MailKit.SendRequest(msg), ct);
            await client.DisconnectAsync(true, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException($"SMTP : {ex.Message}{Hint(ex.Message, s.UsesOAuth)}", ex);
        }
    }

    // Jeton Entra ID « client credentials », mis en cache jusqu'à expiration
    private string _token = ""; private DateTime _tokenExp; private string _tokenKey = "";
    private readonly SemaphoreSlim _tokenLock = new(1, 1);

    private async Task<string> GetAccessTokenAsync(SmtpOptions s, CancellationToken ct)
    {
        var key = $"{s.OAuthTenantId}|{s.OAuthClientId}|{s.OAuthScope}";
        await _tokenLock.WaitAsync(ct);
        try
        {
            if (_tokenKey == key && _tokenExp > DateTime.UtcNow.AddMinutes(1)) return _token;
            var http = httpFactory.CreateClient();
            var url = $"{s.OAuthAuthority.TrimEnd('/')}/{Uri.EscapeDataString(s.OAuthTenantId)}/oauth2/v2.0/token";
            using var resp = await http.PostAsync(url, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = s.OAuthClientId, ["client_secret"] = s.OAuthClientSecret,
                ["scope"] = s.OAuthScope, ["grant_type"] = "client_credentials",
            }), ct);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            if (!resp.IsSuccessStatusCode || !root.TryGetProperty("access_token", out var at))
            {
                var err = root.TryGetProperty("error_description", out var d) ? d.GetString() : root.TryGetProperty("error", out var e) ? e.GetString() : "réponse invalide";
                throw new InvalidOperationException($"Jeton OAuth refusé (HTTP {(int)resp.StatusCode}) : {err?.Split("\r\n")[0]}");
            }
            _token = at.GetString()!;
            _tokenExp = DateTime.UtcNow.AddSeconds(root.TryGetProperty("expires_in", out var ei) ? ei.GetInt32() : 3600);
            _tokenKey = key;
            return _token;
        }
        finally { _tokenLock.Release(); }
    }

    // Explications des refus Microsoft 365 les plus courants
    private static string Hint(string text, bool oauth)
    {
        if (text.Contains("5.7.30")) return " → Microsoft 365 a désactivé l'authentification simple (SMTP AUTH Basic) : utilisez OAuth (SMTP_OAUTH_*).";
        if (oauth && (text.Contains("535") || text.Contains("XOAUTH2", StringComparison.OrdinalIgnoreCase) || text.Contains("Authentication", StringComparison.OrdinalIgnoreCase)))
            return " → vérifier l'enregistrement d'application (permission SMTP.SendAsApp), le principal de service Exchange et le droit FullAccess sur la boîte.";
        if (text.Contains("5.7.139") || text.Contains("5.7.3 ") || text.Contains("5.7.8") || text.Contains("535"))
            return " → Identifiants refusés ou SMTP AUTH désactivé : vérifier le mot de passe / l'OAuth, « Set-CASMailbox -SmtpClientAuthenticationDisabled $false » sur la boîte, et que les « Security defaults » ne bloquent pas l'authentification simple.";
        if (text.Contains("5.7.60") || text.Contains("5.7.57") || text.Contains("5.2.252"))
            return " → L'expéditeur (SMTP_FROM) doit être la boîte authentifiée (SMTP_USER) ou disposer du droit « Envoyer en tant que ».";
        return "";
    }

    // ---------- Mandrill ----------
    private async Task SendMandrillAsync(IReadOnlyCollection<string> to, string subject, string text, CancellationToken ct)
    {
        var m = Opt.Mandrill;
        var http = httpFactory.CreateClient();
        http.Timeout = TimeSpan.FromSeconds(20);
        var message = new Dictionary<string, object?>
        {
            ["subject"] = subject, ["text"] = text,
            ["from_email"] = MandrillFrom, ["from_name"] = m.FromName,
            ["to"] = to.Select(t => new { email = t, type = "to" }).ToArray(),
            ["track_opens"] = false, ["track_clicks"] = false, ["view_content_link"] = false,
            ["auto_text"] = false, ["important"] = false, ["tags"] = new[] { "repulse" },
        };
        if (!string.IsNullOrWhiteSpace(m.Subaccount)) message["subaccount"] = m.Subaccount;

        using var resp = await http.PostAsJsonAsync($"{m.ApiUrl.TrimEnd('/')}/messages/send", new { key = m.ApiKey, message }, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        JsonElement root;
        try { root = JsonDocument.Parse(body).RootElement; } catch { root = default; }

        if (!resp.IsSuccessStatusCode || root.ValueKind != JsonValueKind.Array)
        {
            var name = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("name", out var n) ? n.GetString() : null;
            var msg = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("message", out var mm) ? mm.GetString() : $"HTTP {(int)resp.StatusCode}";
            throw new InvalidOperationException($"Mandrill : {msg}{(name != null ? $" ({name})" : "")}{MandrillHint(name, null)}");
        }
        foreach (var st in root.EnumerateArray())
        {
            var status = st.TryGetProperty("status", out var s) ? s.GetString() : "";
            if (status is "sent" or "queued" or "scheduled") continue;
            var reason = st.TryGetProperty("reject_reason", out var r) ? r.GetString() : null;
            throw new InvalidOperationException($"Mandrill a refusé l'envoi : {status}{(reason != null ? " / " + reason : "")}{MandrillHint(null, reason)}");
        }
        logger.LogDebug("Mandrill : message envoyé à {Count} destinataire(s)", to.Count);
    }

    private static string MandrillHint(string? code, string? reason)
    {
        if (code == "Invalid_Key") return " → clé API Mandrill invalide (Mailchimp > Transactional > Paramètres > SMTP & API).";
        if ((reason ?? "").Contains("unsigned") || (reason ?? "").Contains("invalid-sender") || code == "ValidationError")
            return " → domaine d'envoi non vérifié : ajouter le domaine dans Mandrill (Sending Domains) avec SPF et DKIM.";
        if (reason == "test-mode-limit") return " → compte Mandrill en mode test : limite atteinte.";
        return "";
    }
}
