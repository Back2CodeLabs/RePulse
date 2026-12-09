using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Repulse.Api.Services;

namespace Repulse.Api.Controllers;

/// <summary>
/// Serveur MCP (Model Context Protocol, transport « Streamable HTTP », réponses JSON) : POST /api/mcp.
/// Authentification par clé d'API RePulse (Authorization: Bearer rp_…). Outils en lecture seule, plus scan_repo.
/// </summary>
[ApiController]
[Route("api/mcp")]
[ApiExplorerSettings(IgnoreApi = true)]
public class McpController(AgentService agent, ILogger<McpController> logger) : ControllerBase
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string Version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "?";

    private static readonly object RepoArgs = new
    {
        type = "object",
        properties = new Dictionary<string, object>
        {
            ["url"] = new { type = "string", description = "URL Azure DevOps du dépôt (…/{projet}/_git/{dépôt}). Prioritaire." },
            ["repo"] = new { type = "string", description = "Nom ou id du dépôt (si pas d'URL)." },
            ["project"] = new { type = "string", description = "Projet, pour lever une ambiguïté de nom." },
            ["source"] = new { type = "string", description = "Source RePulse, pour lever une ambiguïté de nom." },
        },
    };

    private static readonly object[] Tools =
    [
        new { name = "list_repos", description = "Liste les dépôts suivis par RePulse (source, projet, nom, id, URL). Filtre optionnel par nom / projet / URL.",
              inputSchema = new { type = "object", properties = new { query = new { type = "string", description = "Texte à chercher (optionnel)" } } },
              annotations = new { readOnlyHint = true } },
        new { name = "scan_repo", description = "Analyse un dépôt maintenant (lecture du code dans Azure DevOps) : failles avec score CVSS, version corrective et fichiers concernés, frameworks avec dates de fin de support. Peut prendre jusqu'à une minute.",
              inputSchema = RepoArgs, annotations = new { readOnlyHint = true, openWorldHint = true } },
        new { name = "get_repo_vulnerabilities", description = "Failles et frameworks d'un dépôt d'après le dernier scan complet, sans relancer d'analyse.",
              inputSchema = RepoArgs, annotations = new { readOnlyHint = true } },
        new { name = "get_dashboard", description = "Tableau de bord global (dernier scan complet) : failles par sévérité, dépôts les plus exposés, failles les plus répandues, obsolescence des frameworks.",
              inputSchema = new { type = "object", properties = new { } }, annotations = new { readOnlyHint = true } },
        new { name = "get_eol_status", description = "Frameworks utilisés (Angular, .NET, .NET Framework, Node, React, Vue) avec version, date de fin de support, dernière version et dépôts concernés ; hors support d'abord.",
              inputSchema = new { type = "object", properties = new { } }, annotations = new { readOnlyHint = true } },
    ];

    [HttpGet]
    public IActionResult Get() => StatusCode(405); // pas de flux SSE côté serveur

    [HttpPost]
    public async Task<IActionResult> Post([FromBody] JsonElement msg)
    {
        var id = msg.TryGetProperty("id", out var i) ? JsonNode.Parse(i.GetRawText()) : null;
        var method = msg.TryGetProperty("method", out var m) ? m.GetString() : null;
        var args = msg.TryGetProperty("params", out var p) && p.TryGetProperty("arguments", out var a) ? a : default;

        if (id == null) return Accepted(); // notification (notifications/initialized…)
        try
        {
            object result = method switch
            {
                "initialize" => new
                {
                    protocolVersion = p.TryGetProperty("protocolVersion", out var pv) ? pv.GetString() : "2025-06-18",
                    capabilities = new { tools = new { listChanged = false } },
                    serverInfo = new { name = "repulse", title = "RePulse — sécurité et obsolescence des dépôts", version = Version },
                    instructions = "Outils RePulse : failles (CVE, score CVSS, version corrective) et fins de support des frameworks des dépôts Azure DevOps. Utiliser list_repos pour trouver un dépôt, get_repo_vulnerabilities pour le dernier état connu, scan_repo pour une analyse fraîche.",
                },
                "ping" => new { },
                "tools/list" => new { tools = Tools },
                "tools/call" => await CallAsync(p.GetProperty("name").GetString() ?? "", args),
                _ => throw new MissingMethodException(method),
            };
            return Reply(id, result, null);
        }
        catch (MissingMethodException) { return Reply(id, null, new { code = -32601, message = $"Méthode inconnue : {method}" }); }
        catch (Exception ex) { logger.LogWarning(ex, "MCP {Method}", method); return Reply(id, null, new { code = -32603, message = ex.Message }); }
    }

    private async Task<object> CallAsync(string tool, JsonElement args)
    {
        string? S(string k) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        try
        {
            object data = tool switch
            {
                "list_repos" => await agent.ListReposAsync(S("query")),
                "scan_repo" => await agent.ScanAsync(await agent.ResolveAsync(S("url"), S("source"), S("project"), S("repo")), refresh: true),
                "get_repo_vulnerabilities" => await agent.LastReportAsync(await agent.ResolveAsync(S("url"), S("source"), S("project"), S("repo"))),
                "get_dashboard" => await agent.DashboardAsync() ?? new { message = "Aucun scan complet pour l'instant." },
                "get_eol_status" => (await agent.DashboardAsync()) is { } d
                    ? JsonSerializer.SerializeToNode(d, Json)!["obsolescence"]!
                    : new { message = "Aucun scan complet pour l'instant." },
                _ => throw new ArgumentException($"Outil inconnu : {tool}"),
            };
            var text = JsonSerializer.Serialize(data, Json);
            return new { content = new[] { new { type = "text", text } }, isError = false };
        }
        catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException)
        {
            return new { content = new[] { new { type = "text", text = ex.Message } }, isError = true };
        }
    }

    private IActionResult Reply(JsonNode? id, object? result, object? error) =>
        new JsonResult(error == null ? new { jsonrpc = "2.0", id, result } : new { jsonrpc = "2.0", id, error }, Json);
}
