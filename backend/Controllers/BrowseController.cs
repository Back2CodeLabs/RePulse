using System.Text;
using Microsoft.AspNetCore.Mvc;
using Repulse.Api.Services;

namespace Repulse.Api.Controllers;

/// <summary>
/// Consultation d'un dépôt dans RePulse, en lecture seule : branches, arborescence, fichiers, derniers commits.
/// Passe par le PAT de la source : un utilisateur RePulse voit donc ce que le PAT voit.
/// </summary>
[ApiController]
[Route("api/browse/{source}/{project}/{repoId}")]
public class BrowseController(IEnumerable<AzureDevOpsService> sources) : ControllerBase
{
    private const int MaxPreviewBytes = 1024 * 1024;       // 1 Mo affiché
    private const int MaxDownloadBytes = 50 * 1024 * 1024; // 50 Mo téléchargés

    private AzureDevOpsService? Source(string label) =>
        sources.FirstOrDefault(s => s.Label.Equals(label, StringComparison.OrdinalIgnoreCase));

    private static string NormPath(string? path)
    {
        var p = (path ?? "/").Replace('\\', '/');
        return p.StartsWith('/') ? p : "/" + p;
    }

    [HttpGet]
    public async Task<IActionResult> Info(string source, string project, string repoId)
    {
        var src = Source(source);
        if (src == null) return NotFound(new { error = "Source inconnue." });
        var repo = await src.GetRepositoryAsync(repoId, project);
        if (repo == null) return NotFound(new { error = "Dépôt introuvable ou inaccessible avec le PAT de la source." });
        var branches = await src.GetBranchesAsync(repoId, project);
        return Ok(new
        {
            repo.Id, repo.Name, project = repo.Project?.Name ?? project, source = src.Label, repo.WebUrl, repo.Size,
            defaultBranch = repo.DefaultBranch.Replace("refs/heads/", ""),
            branches,
        });
    }

    [HttpGet("tree")]
    public async Task<IActionResult> Tree(string source, string project, string repoId, [FromQuery] string branch, [FromQuery] string? path)
    {
        var src = Source(source);
        if (src == null) return NotFound(new { error = "Source inconnue." });
        var p = NormPath(path);
        var items = await src.GetFolderAsync(repoId, project, branch, p);
        if (items == null) return NotFound(new { error = "Dossier introuvable sur cette branche." });
        var children = items
            .Where(i => !string.Equals(i.Path.TrimEnd('/'), p.TrimEnd('/'), StringComparison.Ordinal) && i.GitObjectType != "commit")
            .Select(i => new { path = i.Path, name = i.Path[(i.Path.LastIndexOf('/') + 1)..], isFolder = i.IsFolder })
            .OrderByDescending(i => i.isFolder).ThenBy(i => i.name, StringComparer.OrdinalIgnoreCase);
        return Ok(new { path = p, items = children });
    }

    [HttpGet("file")]
    public async Task<IActionResult> File(string source, string project, string repoId, [FromQuery] string branch, [FromQuery] string path)
    {
        var src = Source(source);
        if (src == null) return NotFound(new { error = "Source inconnue." });
        var p = NormPath(path);
        var file = await src.GetFileBytesAsync(repoId, project, branch, p, MaxPreviewBytes);
        if (file == null) return NotFound(new { error = "Fichier introuvable sur cette branche." });

        var (bytes, size) = file.Value;
        var truncated = bytes.Length > MaxPreviewBytes;
        if (truncated) bytes = bytes[..MaxPreviewBytes];
        var binary = LooksBinary(bytes);
        return Ok(new
        {
            path = p, size, truncated, binary,
            content = binary ? null : Decode(bytes, truncated),
        });
    }

    [HttpGet("raw")]
    public async Task<IActionResult> Raw(string source, string project, string repoId, [FromQuery] string branch, [FromQuery] string path)
    {
        var src = Source(source);
        if (src == null) return NotFound(new { error = "Source inconnue." });
        var p = NormPath(path);
        var file = await src.GetFileBytesAsync(repoId, project, branch, p, MaxDownloadBytes);
        if (file == null) return NotFound(new { error = "Fichier introuvable sur cette branche." });
        if (file.Value.Bytes.Length > MaxDownloadBytes) return StatusCode(413, new { error = "Fichier trop volumineux (> 50 Mo) : l'ouvrir dans Azure DevOps." });
        // Toujours en pièce jointe et en octet-stream : jamais interprété par le navigateur (pas de HTML/JS servi depuis RePulse)
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(file.Value.Bytes, "application/octet-stream", p[(p.LastIndexOf('/') + 1)..]);
    }

    [HttpGet("commits")]
    public async Task<IActionResult> Commits(string source, string project, string repoId, [FromQuery] string branch, [FromQuery] string? path, [FromQuery] int top = 30)
    {
        var src = Source(source);
        if (src == null) return NotFound(new { error = "Source inconnue." });
        var commits = await src.GetCommitsAsync(repoId, project, branch, path == null ? null : NormPath(path), Math.Clamp(top, 1, 200));
        return Ok(commits.Select(c => new { c.CommitId, author = c.Author?.Name, date = c.Author?.Date, message = c.Comment }));
    }

    private static bool LooksBinary(byte[] bytes)
    {
        var n = Math.Min(bytes.Length, 8000);
        for (var i = 0; i < n; i++) if (bytes[i] == 0) return true;
        return false;
    }

    private static string Decode(byte[] bytes, bool truncated)
    {
        // BOM UTF-8/UTF-16 respecté ; sinon UTF-8, et Windows-1252 si l'UTF-8 est invalide (vieux fichiers .cs/.sql)
        if (bytes.Length >= 2 && (bytes[0] == 0xFF && bytes[1] == 0xFE || bytes[0] == 0xFE && bytes[1] == 0xFF))
            return new StreamReader(new MemoryStream(bytes), detectEncodingFromByteOrderMarks: true).ReadToEnd();
        if (truncated) return new UTF8Encoding(false).GetString(bytes).TrimStart('\uFEFF'); // coupure possible au milieu d'un caractère
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimStart('﻿'); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); }
    }
}
