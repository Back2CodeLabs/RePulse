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

    public async Task<List<AzureRepo>> GetRepositoriesAsync(string? projectOverride = null)
    {
        var project = projectOverride ?? _project;
        var url = $"{ProjectPath(project)}/_apis/git/repositories?api-version=6.0";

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
            return result?.Value ?? [];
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
