using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Repulse.Api.Options;
using Repulse.Api.Services;

namespace Repulse.Api.Auth;

/// <summary>
/// Codes de connexion à usage unique envoyés par e-mail :
/// code à 6 chiffres valable 10 min, 5 essais, 1 code/min et 5/heure par adresse, 20 demandes
/// et 60 vérifications/heure par IP, réponse identique que l'adresse soit autorisée ou non.
/// </summary>
public class LoginCodeService(UserStore users, MailService mail, IOptions<AuthOptions> opt, ILogger<LoginCodeService> logger)
{
    private static readonly TimeSpan CodeTtl = TimeSpan.FromMinutes(10);
    private const int MaxAttempts = 5;
    private static readonly TimeSpan ResendMin = TimeSpan.FromMinutes(1);
    private const int MaxCodesPerHour = 5, MaxRequestsPerIpHour = 20, MaxVerifyPerIpHour = 60;

    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    private readonly ConcurrentDictionary<string, Otp> _otps = new();
    private readonly ConcurrentDictionary<string, List<DateTime>> _sent = new();
    private readonly ConcurrentDictionary<string, List<DateTime>> _ipHits = new();

    private sealed class Otp { public required byte[] Hash; public DateTime Exp; public int Attempts; }

    public enum Result { Ok, Invalid, Limited }

    public Result RequestCode(string? rawEmail, string ip)
    {
        Cleanup();
        if (!Hit(_ipHits, "req:" + ip, MaxRequestsPerIpHour)) return Result.Limited;
        var email = UserStore.Normalize(rawEmail);
        if (!users.MayLogin(email)) return Result.Ok; // pas d'énumération des comptes

        var times = _sent.GetOrAdd(email, _ => []);
        lock (times)
        {
            times.RemoveAll(t => DateTime.UtcNow - t > TimeSpan.FromHours(1));
            if (times.Count > 0 && DateTime.UtcNow - times[^1] < ResendMin) return Result.Ok;
            if (times.Count >= MaxCodesPerHour) return Result.Ok;
            times.Add(DateTime.UtcNow);
        }

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        _otps[email] = new Otp { Hash = Hash(email, code), Exp = DateTime.UtcNow + CodeTtl };

        // Envoi asynchrone : le temps de réponse ne révèle pas si l'adresse est connue.
        _ = Task.Run(async () =>
        {
            if (opt.Value.DevShowCode) logger.LogWarning("[DEV] Code de connexion pour {Email} : {Code}", email, code);
            if (!mail.IsConfigured)
            {
                if (!opt.Value.DevShowCode) logger.LogError("Aucun transport e-mail configuré : impossible d'envoyer le code (SMTP_* ou MANDRILL_*)");
                return;
            }
            try
            {
                await mail.SendAsync(email, $"Votre code de connexion : {code}",
                    $"Bonjour,\n\nVotre code de connexion à RePulse est :\n\n    {code}\n\n" +
                    $"Il est valable {CodeTtl.TotalMinutes:0} minutes et ne peut être utilisé qu'une fois.\n" +
                    "Si vous n'êtes pas à l'origine de cette demande, ignorez ce message.\n");
            }
            catch (Exception ex) { logger.LogError("Envoi du code impossible : {Error}", ex.Message); }
        });
        return Result.Ok;
    }

    public Result Verify(string? rawEmail, string? rawCode, string ip, out string email)
    {
        email = UserStore.Normalize(rawEmail);
        if (!Hit(_ipHits, "ver:" + ip, MaxVerifyPerIpHour)) return Result.Limited;
        var code = new string((rawCode ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (!_otps.TryGetValue(email, out var o) || o.Exp < DateTime.UtcNow || code.Length != 6 || !code.All(char.IsAsciiDigit))
            return Result.Invalid;
        if (Interlocked.Increment(ref o.Attempts) > MaxAttempts) { _otps.TryRemove(email, out _); return Result.Invalid; }
        if (!CryptographicOperations.FixedTimeEquals(o.Hash, Hash(email, code))) return Result.Invalid;
        _otps.TryRemove(email, out _); // usage unique
        if (!users.MayLogin(email)) return Result.Invalid;
        users.RecordLogin(email);
        return Result.Ok;
    }

    private byte[] Hash(string email, string code) => HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes($"otp:{email}:{code}"));

    private static bool Hit(ConcurrentDictionary<string, List<DateTime>> map, string key, int max)
    {
        var arr = map.GetOrAdd(key, _ => []);
        lock (arr)
        {
            arr.RemoveAll(t => DateTime.UtcNow - t > TimeSpan.FromHours(1));
            if (arr.Count >= max) return false;
            arr.Add(DateTime.UtcNow);
            return true;
        }
    }

    private DateTime _lastCleanup = DateTime.UtcNow;
    private void Cleanup()
    {
        if (DateTime.UtcNow - _lastCleanup < TimeSpan.FromMinutes(10)) return;
        _lastCleanup = DateTime.UtcNow;
        foreach (var (k, v) in _otps) if (v.Exp < DateTime.UtcNow) _otps.TryRemove(k, out _);
        foreach (var map in new[] { _sent, _ipHits })
            foreach (var (k, v) in map) lock (v) if (v.All(t => DateTime.UtcNow - t > TimeSpan.FromHours(1))) map.TryRemove(k, out _);
    }
}
