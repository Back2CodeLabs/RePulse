using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Repulse.Api.Models;

namespace Repulse.Api.Services;

public class AzureDevOpsService
{
    private readonly string _org;
    private readonly string _project;
    private readonly string _pat;
    private readonly string _baseUrl;
    private readonly bool _ignoreSsl;
    private readonly ILogger<AzureDevOpsService> _logger;

    public string Label { get; }
    public string DefaultProject => _project;

    // For DI — reads primary source from IConfiguration
    public AzureDevOpsService(IConfiguration config, ILogger<AzureDevOpsService> logger)
        : this(new AzureDevOpsSourceConfig
        {
            Label               = config["AzureDevOps:Organization"] ?? "Primary",
            Organization        = config["AzureDevOps:Organization"] ?? "",
            Project             = config["AzureDevOps:Project"] ?? "",
            PersonalAccessToken = config["AzureDevOps:PersonalAccessToken"] ?? "",
            ServerUrl           = config["AzureDevOps:ServerUrl"] ?? "",
            IgnoreSslErrors     = config["AzureDevOps:IgnoreSslErrors"]
                                      ?.Equals("true", StringComparison.OrdinalIgnoreCase) == true
        }, logger) { }

    // For programmatic construction (additional sources)
    public AzureDevOpsService(AzureDevOpsSourceConfig sourceConfig, ILogger<AzureDevOpsService> logger)
    {
        Label      = sourceConfig.Label;
        _org       = sourceConfig.Organization;
        _project   = sourceConfig.Project;
        _pat       = sourceConfig.PersonalAccessToken;
        _baseUrl   = string.IsNullOrWhiteSpace(sourceConfig.ServerUrl)
            ? "https://dev.azure.com"
            : sourceConfig.ServerUrl.TrimEnd('/');
        _ignoreSsl = sourceConfig.IgnoreSslErrors;
        _logger    = logger;
    }

    // On-premise: URL = {server}/{collection}/{project}/_apis/...
    // Cloud:      URL = https://dev.azure.com/{org}/{project}/_apis/...
    private string ProjectPath(string project) => $"{_baseUrl}/{_org}/{project}";

    private HttpClient CreateClient()
    {
        var handler = new HttpClientHandler();
        if (_ignoreSsl)
            handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;

        var client = new HttpClient(handler);
        var token = Convert.ToBase64String(Encoding.ASCII.GetBytes($":{_pat}"));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", token);
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    public async Task<List<AzureRepo>> GetRepositoriesAsync(string? projectOverride = null)
    {
        var project = projectOverride ?? _project;
        using var client = CreateClient();
        var url = $"{ProjectPath(project)}/_apis/git/repositories?api-version=6.0";

        try
        {
            var response = await client.GetAsync(url);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync();
            var result = JsonSerializer.Deserialize<AzureRepoListResponse>(json, JsonOptions);
            return result?.Value ?? [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch repositories from Azure DevOps ({Label})", Label);
            return [];
        }
    }

    public async Task<string?> GetFileContentAsync(string repoId, string filePath, string branch, string? projectOverride = null)
    {
        var project = projectOverride ?? _project;
        using var client = CreateClient();
        var encodedPath = Uri.EscapeDataString(filePath);
        // $format=octetStream returns raw file content instead of metadata JSON
        var url = $"{ProjectPath(project)}/_apis/git/repositories/{repoId}/items?path={encodedPath}&versionDescriptor.version={branch}&versionDescriptor.versionType=branch&$format=octetStream&api-version=6.0";

        try
        {
            var response = await client.GetAsync(url);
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
        using var client = CreateClient();
        var url = $"{ProjectPath(project)}/_apis/git/repositories/{repoId}/refs?filter=heads/{branchName}&api-version=6.0";

        try
        {
            var response = await client.GetAsync(url);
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
        using var client = CreateClient();
        var url = $"{ProjectPath(project)}/_apis/git/repositories/{repoId}/commits?searchCriteria.itemVersion.version={branch}&searchCriteria.itemVersion.versionType=branch&searchCriteria.$top=1&api-version=6.0";

        try
        {
            var response = await client.GetAsync(url);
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
        using var client = CreateClient();
        var url = $"{ProjectPath(project)}/_apis/git/repositories/{repoId}/items?scopePath=/&recursionLevel=full&versionDescriptor.version={branch}&versionDescriptor.versionType=branch&api-version=6.0";

        try
        {
            var response = await client.GetAsync(url);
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
