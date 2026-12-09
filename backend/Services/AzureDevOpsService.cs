using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Repulse.Api.Models;

namespace Repulse.Api.Services;

public class AzureDevOpsService : IDisposable
{
    private readonly string _org;
    private readonly string _project;
    private readonly string _baseUrl;
    private readonly ILogger<AzureDevOpsService> _logger;
    private readonly HttpClient _client;
    private readonly SemaphoreSlim _throttle;

    public string Label { get; }
    public string DefaultProject => _project;

    /// <summary>Dernière erreur rencontrée en listant les dépôts (null si le dernier appel a réussi).</summary>
    public string? LastError { get; private set; }

    public AzureDevOpsService(AzureDevOpsSourceConfig sourceConfig, ILogger<AzureDevOpsService> logger, int maxConcurrentRequests = 8)
    {
        Label      = sourceConfig.Label;
        _org       = sourceConfig.Organization;
        _project   = sourceConfig.Project;
        _baseUrl   = string.IsNullOrWhiteSpace(sourceConfig.ServerUrl)
            ? "https://dev.azure.com"
            : sourceConfig.ServerUrl.TrimEnd('/');
        _logger    = logger;
        _throttle  = new SemaphoreSlim(Math.Max(1, maxConcurrentRequests));

        // Un seul HttpClient par source, réutilisé (évite l'épuisement des sockets d'un client par requête).
        var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10) };
        if (sourceConfig.IgnoreSslErrors)
            handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;

        _client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        var token = Convert.ToBase64String(Encoding.ASCII.GetBytes($":{sourceConfig.PersonalAccessToken}"));
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", token);
        _client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    // On-premise: URL = {server}/{collection}/{project}/_apis/...
    // Cloud:      URL = https://dev.azure.com/{org}/{project}/_apis/...
    private string ProjectPath(string project) => $"{_baseUrl}/{Uri.EscapeDataString(_org)}/{Uri.EscapeDataString(project)}";

    private async Task<HttpResponseMessage> GetAsync(string url)
    {
        await _throttle.WaitAsync();
        try { return await _client.GetAsync(url); }
        finally { _throttle.Release(); }
    }

    public void Dispose()
    {
        _client.Dispose();
        _throttle.Dispose();
    }

    /// <summary>
    /// Project de la source : un projet, une liste « A,B », ou « * » / vide = tous les projets de l'organisation (collection).
    /// </summary>
    private List<string>? ProjectList =>
        string.IsNullOrWhiteSpace(_project) || _project.Trim() == "*"
            ? null
            : [.. _project.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    public async Task<List<AzureRepo>> GetRepositoriesAsync(string? projectOverride = null)
    {
        var projects = projectOverride != null ? [projectOverride] : ProjectList;
        // Un seul projet : API du projet ; plusieurs ou tous : API de l'organisation, filtrée par nom de projet
        var url = projects is [var single]
            ? $"{ProjectPath(single)}/_apis/git/repositories?api-version=6.0"
            : $"{_baseUrl}/{Uri.EscapeDataString(_org)}/_apis/git/repositories?api-version=6.0";

        try
        {
            using var response = await GetAsync(url);
            if (!response.IsSuccessStatusCode)
            {
                LastError = $"HTTP {(int)response.StatusCode} {response.ReasonPhrase} en listant les dépôts"
                          + (response.StatusCode is System.Net.HttpStatusCode.Unauthorized ? " (PAT invalide ou expiré ?)" : "");
                _logger.LogError("Failed to fetch repositories from Azure DevOps ({Label}): {Error}", Label, LastError);
                return [];
            }
            var json = await response.Content.ReadAsStringAsync();
            var result = JsonSerializer.Deserialize<AzureRepoListResponse>(json, JsonOptions);
            LastError = null;
            var repos = result?.Value ?? [];
            if (projects is { Count: > 1 })
                repos = [.. repos.Where(r => projects.Contains(r.Project?.Name ?? "", StringComparer.OrdinalIgnoreCase))];
            return [.. repos.Where(r => !r.IsDisabled)];
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _logger.LogError(ex, "Failed to fetch repositories from Azure DevOps ({Label})", Label);
            return [];
        }
    }

    public async Task<string?> GetFileContentAsync(string repoId, string filePath, string branch, string? projectOverride = null)
    {
        var project = projectOverride ?? _project;
        var encodedPath = Uri.EscapeDataString(filePath);
        // $format=octetStream returns raw file content instead of metadata JSON
        var url = $"{ProjectPath(project)}/_apis/git/repositories/{repoId}/items?path={encodedPath}&versionDescriptor.version={Uri.EscapeDataString(branch)}&versionDescriptor.versionType=branch&$format=octetStream&api-version=6.0";

        try
        {
            using var response = await GetAsync(url);
            if (!response.IsSuccessStatusCode) return null;
            return await response.Content.ReadAsStringAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "File {File} not found on branch {Branch} of repo {Repo}", filePath, branch, repoId);
            return null;
        }
    }

    public async Task<AzureBranchRef?> GetBranchAsync(string repoId, string branchName, string? projectOverride = null)
    {
        var project = projectOverride ?? _project;
        var url = $"{ProjectPath(project)}/_apis/git/repositories/{repoId}/refs?filter={Uri.EscapeDataString("heads/" + branchName)}&api-version=6.0";

        try
        {
            using var response = await GetAsync(url);
            if (!response.IsSuccessStatusCode) return null;
            var json = await response.Content.ReadAsStringAsync();
            var result = JsonSerializer.Deserialize<AzureRefListResponse>(json, JsonOptions);
            return result?.Value?.FirstOrDefault(r => r.Name == $"refs/heads/{branchName}");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Branch {Branch} not found in repo {Repo}", branchName, repoId);
            return null;
        }
    }

    public async Task<AzureCommit?> GetLastCommitAsync(string repoId, string branch, string? projectOverride = null)
    {
        var project = projectOverride ?? _project;
        var url = $"{ProjectPath(project)}/_apis/git/repositories/{repoId}/commits?searchCriteria.itemVersion.version={Uri.EscapeDataString(branch)}&searchCriteria.itemVersion.versionType=branch&searchCriteria.$top=1&api-version=6.0";

        try
        {
            using var response = await GetAsync(url);
            if (!response.IsSuccessStatusCode) return null;
            var json = await response.Content.ReadAsStringAsync();
            var result = JsonSerializer.Deserialize<AzureCommitListResponse>(json, JsonOptions);
            return result?.Value?.FirstOrDefault();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not get last commit for branch {Branch}", branch);
            return null;
        }
    }

    // Returns flat list of all file paths in the repo for a given branch (no folders)
    public async Task<List<string>> GetFileListAsync(string repoId, string branch, string? projectOverride = null)
    {
        var project = projectOverride ?? _project;
        var url = $"{ProjectPath(project)}/_apis/git/repositories/{repoId}/items?scopePath=/&recursionLevel=full&versionDescriptor.version={Uri.EscapeDataString(branch)}&versionDescriptor.versionType=branch&api-version=6.0";

        try
        {
            using var response = await GetAsync(url);
            if (!response.IsSuccessStatusCode) return [];
            var json = await response.Content.ReadAsStringAsync();
            var result = JsonSerializer.Deserialize<AzureItemListResponse>(json, JsonOptions);
            return result?.Value?
                .Where(i => !i.IsFolder)
                .Select(i => i.Path)
                .ToList() ?? [];
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not list files for repo {Repo} branch {Branch}", repoId, branch);
            return [];
        }
    }

    // ---------- Consultation du dépôt (lecture seule) ----------

    private string RepoApi(string repoId, string project) =>
        $"{ProjectPath(project)}/_apis/git/repositories/{Uri.EscapeDataString(repoId)}";

    private static string Version(string branch) =>
        $"versionDescriptor.version={Uri.EscapeDataString(branch)}&versionDescriptor.versionType=branch";

    public async Task<AzureRepoDetails?> GetRepositoryAsync(string repoId, string project)
    {
        using var response = await GetAsync($"{RepoApi(repoId, project)}?api-version=6.0");
        if (!response.IsSuccessStatusCode) return null;
        return JsonSerializer.Deserialize<AzureRepoDetails>(await response.Content.ReadAsStringAsync(), JsonOptions);
    }

    public async Task<List<string>> GetBranchesAsync(string repoId, string project)
    {
        using var response = await GetAsync($"{RepoApi(repoId, project)}/refs?filter=heads/&api-version=6.0");
        if (!response.IsSuccessStatusCode) return [];
        var result = JsonSerializer.Deserialize<AzureRefListResponse>(await response.Content.ReadAsStringAsync(), JsonOptions);
        return result?.Value.Select(r => r.Name.Replace("refs/heads/", "")).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList() ?? [];
    }

    /// <summary>Contenu d'un dossier (un niveau). null si la branche ou le chemin n'existe pas.</summary>
    public async Task<List<AzureTreeItem>?> GetFolderAsync(string repoId, string project, string branch, string path)
    {
        var url = $"{RepoApi(repoId, project)}/items?scopePath={Uri.EscapeDataString(path)}&recursionLevel=OneLevel&{Version(branch)}&api-version=6.0";
        using var response = await GetAsync(url);
        if (!response.IsSuccessStatusCode) return null;
        var result = JsonSerializer.Deserialize<AzureTreeListResponse>(await response.Content.ReadAsStringAsync(), JsonOptions);
        return result?.Value ?? [];
    }

    /// <summary>Octets bruts d'un fichier, tronqués à maxBytes. null si introuvable.</summary>
    public async Task<(byte[] Bytes, long Size)?> GetFileBytesAsync(string repoId, string project, string branch, string path, int maxBytes)
    {
        var url = $"{RepoApi(repoId, project)}/items?path={Uri.EscapeDataString(path)}&{Version(branch)}&$format=octetStream&api-version=6.0";
        await _throttle.WaitAsync();
        try
        {
            using var response = await _client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode) return null;
            var size = response.Content.Headers.ContentLength ?? -1;
            await using var stream = await response.Content.ReadAsStreamAsync();
            var buffer = new byte[maxBytes + 1];
            var read = 0;
            int n;
            while (read < buffer.Length && (n = await stream.ReadAsync(buffer.AsMemory(read))) > 0) read += n;
            return (buffer[..read], size >= 0 ? size : read);
        }
        finally { _throttle.Release(); }
    }

    public async Task<List<AzureCommit>> GetCommitsAsync(string repoId, string project, string branch, string? path, int top)
    {
        var url = $"{RepoApi(repoId, project)}/commits?searchCriteria.itemVersion.version={Uri.EscapeDataString(branch)}&searchCriteria.itemVersion.versionType=branch&searchCriteria.$top={top}"
                + (string.IsNullOrEmpty(path) || path == "/" ? "" : $"&searchCriteria.itemPath={Uri.EscapeDataString(path)}")
                + "&api-version=6.0";
        using var response = await GetAsync(url);
        if (!response.IsSuccessStatusCode) return [];
        var result = JsonSerializer.Deserialize<AzureCommitListResponse>(await response.Content.ReadAsStringAsync(), JsonOptions);
        return result?.Value ?? [];
    }

    // ---------- Work items (création d'US de remédiation) ----------

    /// <summary>Types de work items du projet (User Story, Product Backlog Item, Issue…). Lève une exception explicite si le PAT n'a pas le droit.</summary>
    public async Task<List<string>> GetWorkItemTypesAsync(string project)
    {
        using var response = await GetAsync($"{ProjectPath(project)}/_apis/wit/workitemtypes?api-version=6.0");
        await EnsureWitAccess(response);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return [.. doc.RootElement.GetProperty("value").EnumerateArray()
            .Where(t => !(t.TryGetProperty("isDisabled", out var d) && d.GetBoolean()))
            .Select(t => t.GetProperty("name").GetString() ?? "")];
    }

    /// <summary>Noms de référence des champs d'un type de work item (pour ne renseigner que ceux qui existent).</summary>
    public async Task<HashSet<string>> GetWorkItemFieldsAsync(string project, string type)
    {
        using var response = await GetAsync($"{ProjectPath(project)}/_apis/wit/workitemtypes/{Uri.EscapeDataString(type)}/fields?api-version=6.0");
        await EnsureWitAccess(response);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return [.. doc.RootElement.GetProperty("value").EnumerateArray().Select(f => f.GetProperty("referenceName").GetString() ?? "")];
    }

    /// <summary>Crée un work item (validateOnly : contrôle par Azure DevOps sans rien enregistrer).</summary>
    public async Task<(int Id, string Url)> CreateWorkItemAsync(string project, string type, IReadOnlyDictionary<string, string> fields, string? hyperlink, bool validateOnly)
    {
        var ops = fields.Select(f => (object)new { op = "add", path = $"/fields/{f.Key}", value = f.Value }).ToList();
        if (!string.IsNullOrEmpty(hyperlink))
            ops.Add(new { op = "add", path = "/relations/-", value = new { rel = "Hyperlink", url = hyperlink, attributes = new { comment = "Dépôt analysé par RePulse" } } });
        var url = $"{ProjectPath(project)}/_apis/wit/workitems/${Uri.EscapeDataString(type)}?api-version=6.0" + (validateOnly ? "&validateOnly=true" : "");
        using var content = new StringContent(JsonSerializer.Serialize(ops), Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json-patch+json");
        await _throttle.WaitAsync();
        try
        {
            using var response = await _client.PostAsync(url, content);
            await EnsureWitAccess(response);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var id = doc.RootElement.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.Number ? i.GetInt32() : 0;
            var web = doc.RootElement.TryGetProperty("_links", out var l) && l.TryGetProperty("html", out var h) ? h.GetProperty("href").GetString() ?? "" : "";
            return (id, web);
        }
        finally { _throttle.Release(); }
    }

    private static async Task EnsureWitAccess(HttpResponseMessage response)
    {
        // 203 = page de connexion HTML renvoyée à un PAT refusé par certains serveurs
        if (response.IsSuccessStatusCode && (int)response.StatusCode != 203) return;
        var body = await response.Content.ReadAsStringAsync();
        string? message = null;
        try { using var d = JsonDocument.Parse(body); message = d.RootElement.TryGetProperty("message", out var m) ? m.GetString() : null; } catch { }
        throw (int)response.StatusCode switch
        {
            401 or 403 or 203 => new InvalidOperationException("Le PAT de cette source n'a pas le droit de créer des work items : scope « Work Items (Read & write) » requis."),
            _ => new InvalidOperationException($"Azure DevOps a refusé la demande (HTTP {(int)response.StatusCode}) : {message ?? body[..Math.Min(body.Length, 300)]}"),
        };
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };
}

public class AzureRepoListResponse { public List<AzureRepo> Value { get; set; } = []; }
public class AzureRefListResponse { public List<AzureBranchRef> Value { get; set; } = []; }
public class AzureCommitListResponse { public List<AzureCommit> Value { get; set; } = []; }
public class AzureItemListResponse { public List<AzureItem> Value { get; set; } = []; }
public class AzureItem { public string Path { get; set; } = ""; public bool IsFolder { get; set; } }
public class AzureTreeListResponse { public List<AzureTreeItem> Value { get; set; } = []; }
public class AzureTreeItem
{
    public string Path { get; set; } = "";
    public bool IsFolder { get; set; }
    public string GitObjectType { get; set; } = "";
    public string CommitId { get; set; } = "";
}

public class AzureRepoDetails
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string DefaultBranch { get; set; } = "";
    public string WebUrl { get; set; } = "";
    public long Size { get; set; }
    public AzureRepoProject? Project { get; set; }
}

public class AzureRepo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public AzureRepoProject? Project { get; set; }
    public string RemoteUrl { get; set; } = "";
    public string WebUrl { get; set; } = "";
    /// <summary>Dépôt désactivé dans Azure DevOps : inaccessible, ignoré.</summary>
    public bool IsDisabled { get; set; }
}

public class AzureRepoProject
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
}

public class AzureBranchRef
{
    public string Name { get; set; } = "";
    public string ObjectId { get; set; } = "";
}

public class AzureCommit
{
    public string CommitId { get; set; } = "";
    public AzureCommitAuthor? Author { get; set; }
    public string Comment { get; set; } = "";
}

public class AzureCommitAuthor
{
    public string Name { get; set; } = "";
    public DateTime Date { get; set; }
}
