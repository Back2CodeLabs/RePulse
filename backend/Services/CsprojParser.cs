using System.Xml.Linq;

namespace Repulse.Api.Services;

/// <summary>Lecture tolérante des PackageReference d'un .csproj (attribut ou élément Version, Include ou Update).</summary>
public static class CsprojParser
{
    public static Dictionary<string, string> ParsePackages(string csproj)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        XDocument doc;
        try { doc = XDocument.Parse(csproj); }
        catch { return result; }

        foreach (var el in doc.Descendants().Where(e => e.Name.LocalName == "PackageReference"))
        {
            var name = (string?)el.Attribute("Include") ?? (string?)el.Attribute("Update");
            if (string.IsNullOrWhiteSpace(name)) continue;

            var version = (string?)el.Attribute("Version")
                       ?? (string?)el.Attribute("VersionOverride")
                       ?? el.Elements().FirstOrDefault(c => c.Name.LocalName is "Version" or "VersionOverride")?.Value;

            // Sans version (gestion centralisée Directory.Packages.props) : on garde le nom, version inconnue.
            result.TryAdd(name.Trim(), version?.Trim() ?? "");
        }
        return result;
    }
}
