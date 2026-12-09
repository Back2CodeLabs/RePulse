using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Repulse.Api.Services;

/// <summary>Dépendance détectée dans un dépôt. Ecosystem : npm | NuGet | PyPI | Maven (noms OSV).</summary>
public record PackageRef(string Ecosystem, string Name, string Version, bool Direct);

public static partial class PackageParsers
{
    // ---------- npm ----------

    /// <summary>Dépendances directes déclarées dans package.json (version = borne basse de la plage).</summary>
    public static List<PackageRef> NpmManifest(string packageJson)
    {
        var result = new List<PackageRef>();
        try
        {
            using var doc = JsonDocument.Parse(packageJson);
            foreach (var section in new[] { "dependencies", "devDependencies" })
            {
                if (!doc.RootElement.TryGetProperty(section, out var deps) || deps.ValueKind != JsonValueKind.Object) continue;
                foreach (var dep in deps.EnumerateObject())
                {
                    var v = CleanNpmRange(dep.Value.GetString());
                    if (v != null && result.All(r => r.Name != dep.Name)) result.Add(new("npm", dep.Name, v, true));
                }
            }
        }
        catch (JsonException) { }
        return result;
    }

    /// <summary>
    /// Versions réellement installées (directes ET transitives) depuis package-lock.json
    /// (lockfileVersion 2/3 : clé "packages" ; v1 : arbre "dependencies").
    /// </summary>
    public static List<PackageRef> NpmLock(string lockJson, string? packageJson)
    {
        var direct = packageJson != null ? NpmManifest(packageJson).Select(p => p.Name).ToHashSet() : [];
        var seen = new HashSet<string>();
        var result = new List<PackageRef>();
        void Add(string name, string? version)
        {
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(version) || !char.IsAsciiDigit(version[0])) return;
            if (seen.Add($"{name}@{version}")) result.Add(new("npm", name, version, direct.Contains(name)));
        }

        using var doc = JsonDocument.Parse(lockJson);
        var root = doc.RootElement;
        if (root.TryGetProperty("packages", out var packages) && packages.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in packages.EnumerateObject())
            {
                var idx = p.Name.LastIndexOf("node_modules/", StringComparison.Ordinal);
                if (idx < 0) continue; // "" = le projet lui-même, ou paquet de workspace
                if (p.Value.TryGetProperty("link", out var link) && link.ValueKind == JsonValueKind.True) continue;
                var name = p.Value.TryGetProperty("name", out var n) ? n.GetString()! : p.Name[(idx + "node_modules/".Length)..];
                Add(name, p.Value.TryGetProperty("version", out var v) ? v.GetString() : null);
            }
        }
        else if (root.TryGetProperty("dependencies", out var deps))
        {
            void Walk(JsonElement d)
            {
                foreach (var p in d.EnumerateObject())
                {
                    Add(p.Name, p.Value.TryGetProperty("version", out var v) ? v.GetString() : null);
                    if (p.Value.TryGetProperty("dependencies", out var sub)) Walk(sub);
                }
            }
            Walk(deps);
        }
        return result;
    }

    private static string? CleanNpmRange(string? range)
    {
        var m = NpmVersionRegex().Match(range ?? "");
        return m.Success ? m.Value : null; // "workspace:*", "file:..", "latest", URL git… → ignorés
    }

    // ---------- NuGet ----------

    /// <summary>Directory.Packages.props (gestion centralisée) : nom → version.</summary>
    public static Dictionary<string, string> CentralPackageVersions(string props)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var el in XDocument.Parse(props).Descendants().Where(e => e.Name.LocalName == "PackageVersion"))
            {
                var name = (string?)el.Attribute("Include") ?? (string?)el.Attribute("Update");
                var version = (string?)el.Attribute("Version") ?? el.Elements().FirstOrDefault(c => c.Name.LocalName == "Version")?.Value;
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(version)) result[name.Trim()] = version.Trim();
            }
        }
        catch (System.Xml.XmlException) { }
        return result;
    }

    // ---------- PyPI ----------

    /// <summary>requirements.txt : seules les versions épinglées (==) sont vérifiables.</summary>
    public static List<PackageRef> PipRequirements(string text)
    {
        var result = new List<PackageRef>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Split('#')[0].Trim();
            var m = PipPinRegex().Match(line);
            if (m.Success) result.Add(new("PyPI", m.Groups[1].Value, m.Groups[2].Value, true));
        }
        return result;
    }

    // ---------- Maven ----------

    /// <summary>pom.xml : dépendances avec version explicite (les ${propriétés} du même pom sont résolues).</summary>
    public static List<PackageRef> MavenPom(string pom)
    {
        var result = new List<PackageRef>();
        XDocument doc;
        try { doc = XDocument.Parse(pom); } catch (System.Xml.XmlException) { return result; }

        var props = doc.Descendants().Where(e => e.Name.LocalName == "properties").SelectMany(p => p.Elements())
            .GroupBy(e => e.Name.LocalName).ToDictionary(g => g.Key, g => g.First().Value.Trim());
        string Resolve(string v) => PropRegex().Replace(v, m => props.GetValueOrDefault(m.Groups[1].Value, m.Value));

        foreach (var dep in doc.Descendants().Where(e => e.Name.LocalName == "dependency"))
        {
            string? Child(string n) => dep.Elements().FirstOrDefault(c => c.Name.LocalName == n)?.Value.Trim();
            var g = Child("groupId"); var a = Child("artifactId"); var v = Child("version");
            if (g == null || a == null || v == null) continue;
            v = Resolve(v);
            if (v.Contains("${") || v.StartsWith('[') || v.StartsWith('(')) continue;
            result.Add(new("Maven", $"{Resolve(g)}:{Resolve(a)}", v, true));
        }
        return result;
    }

    [GeneratedRegex(@"\d+\.\d+(\.\d+)?(-[0-9A-Za-z.-]+)?")]
    private static partial Regex NpmVersionRegex();
    [GeneratedRegex(@"^([A-Za-z0-9][A-Za-z0-9._-]*)(?:\[[^\]]*\])?\s*==\s*([0-9][^\s;,]*)")]
    private static partial Regex PipPinRegex();
    [GeneratedRegex(@"\$\{([^}]+)\}")]
    private static partial Regex PropRegex();
}
