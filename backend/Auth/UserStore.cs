using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Repulse.Api.Options;

namespace Repulse.Api.Auth;

public class AppUser
{
    public string Email { get; set; } = "";
    public string Role { get; set; } = "user"; // user | admin
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastLogin { get; set; }
}

/// <summary>
/// Utilisateurs autorisés (fichier data/users.json). Peut se connecter : un administrateur déclaré
/// (ADMIN_EMAILS), un utilisateur ajouté par un administrateur, ou toute adresse d'un domaine autorisé.
/// </summary>
public partial class UserStore
{
    private readonly AuthOptions _opt;
    private readonly string _path;
    private readonly Lock _lock = new();
    private Dictionary<string, AppUser> _users;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public UserStore(IOptions<AuthOptions> opt, IOptions<AppOptions> app)
    {
        _opt = opt.Value;
        Directory.CreateDirectory(app.Value.DataDir);
        _path = Path.Combine(app.Value.DataDir, "users.json");
        _users = File.Exists(_path)
            ? (JsonSerializer.Deserialize<List<AppUser>>(File.ReadAllText(_path)) ?? []).ToDictionary(u => u.Email, StringComparer.OrdinalIgnoreCase)
            : new(StringComparer.OrdinalIgnoreCase);
    }

    public static string Normalize(string? email) => (email ?? "").Trim().ToLowerInvariant();
    public static bool IsValid(string email) => email.Length <= 254 && EmailRegex().IsMatch(email);

    public bool IsEnvAdmin(string email) => _opt.AdminList.Contains(Normalize(email));
    private bool DomainAllowed(string email) => _opt.DomainList.Contains(email.Split('@').Last());

    public string? Origin(string email)
    {
        email = Normalize(email);
        if (IsEnvAdmin(email)) return "env";
        lock (_lock) if (_users.ContainsKey(email)) return "store";
        return DomainAllowed(email) ? "domain" : null;
    }

    public bool MayLogin(string email)
    {
        email = Normalize(email);
        return IsValid(email) && Origin(email) != null;
    }

    public string RoleOf(string email)
    {
        email = Normalize(email);
        if (IsEnvAdmin(email)) return "admin";
        lock (_lock) return _users.TryGetValue(email, out var u) ? u.Role : "user";
    }

    public void RecordLogin(string email)
    {
        email = Normalize(email);
        lock (_lock)
        {
            if (!_users.TryGetValue(email, out var u))
                _users[email] = u = new AppUser { Email = email, Role = IsEnvAdmin(email) ? "admin" : "user" };
            u.LastLogin = DateTime.UtcNow;
            Save();
        }
    }

    public record UserView(string Email, string Role, string Origin, DateTime? CreatedAt, DateTime? LastLogin);

    public List<UserView> List()
    {
        lock (_lock)
        {
            var known = _users.Values.Select(u => new UserView(u.Email, RoleOf(u.Email), IsEnvAdmin(u.Email) ? "env" : "store", u.CreatedAt, u.LastLogin));
            var envOnly = _opt.AdminList.Where(a => !_users.ContainsKey(a)).Select(a => new UserView(a, "admin", "env", null, null));
            return [.. known.Concat(envOnly).OrderBy(x => x.Email)];
        }
    }

    public AppUser Upsert(string email, string role)
    {
        email = Normalize(email);
        if (!IsValid(email)) throw new ArgumentException("Adresse e-mail invalide");
        if (role is not ("admin" or "user")) throw new ArgumentException("Rôle invalide (admin | user)");
        lock (_lock)
        {
            if (!_users.TryGetValue(email, out var u)) _users[email] = u = new AppUser { Email = email };
            u.Role = role;
            Save();
            return u;
        }
    }

    public bool Delete(string email)
    {
        email = Normalize(email);
        lock (_lock)
        {
            var removed = _users.Remove(email);
            if (removed) Save();
            return removed;
        }
    }

    private void Save()
    {
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_users.Values.OrderBy(u => u.Email).ToList(), Json));
        File.Move(tmp, _path, overwrite: true);
    }

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailRegex();
}
