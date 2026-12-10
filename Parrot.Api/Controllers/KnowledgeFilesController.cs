using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Parrot.Api.Security;
using Parrot.Application.Auth;
using Parrot.Application.Logging;
using Parrot.Application.Storage;
using Parrot.Domain.Exceptions;

namespace Parrot.Api.Controllers;

/// <summary>
/// Stores files the Knowledge page uploads so Omni can read them.
///
/// Upload (POST /api/knowledge/files): the owner's browser sends a file; Parrot stores it in
/// private storage and returns a file_id. That id is passed to Omni, which fetches the bytes
/// from the internal endpoint below when it is ready to read the file.
///
/// Serve (GET /api/internal/knowledge/files/{id}): called by Omni using its service token.
/// Anonymous access would let anyone enumerate files by id, so the endpoint requires a valid
/// service token and reconstructs the key from the token's tenant claim.
/// </summary>
[ApiController]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class KnowledgeFilesController(IPrivateObjectStorage storage, IAppLogger<KnowledgeFilesController> logger) : ControllerBase
{
    private const long MaxFileBytes = 10 * 1024 * 1024;
    private const string KeyPrefix = "knowledge-files";

    // ── Upload ─────────────────────────────────────────────────────────────

    [HttpPost("api/knowledge/files")]
    [Authorize]
    [RequestSizeLimit(MaxFileBytes + 65536)] // extra for multipart overhead
    public async Task<IActionResult> Upload(IFormFile file, CancellationToken cancellationToken)
    {
        if (file.Length == 0 || file.Length > MaxFileBytes)
            return BadRequest(new { ErrorCode = "INVALID_FILE", Message = "File must be between 1 B and 10 MB." });

        // Key on the workspace owner's user ID (AiTenantId), not the workspace ID.
        // Omni's service token carries tenant_id = owner user ID (how ServiceTokenFactory mints it),
        // so the serve endpoint reconstructs the same key; workspace_id differs on multi-workspace accounts.
        string workspaceId = User.AiTenantId()
            ?? throw new UnauthorizedException("Sign in to continue.");

        string fileId = Guid.NewGuid().ToString("N");
        string key = StorageKey(workspaceId, fileId);
        string contentType = string.IsNullOrEmpty(file.ContentType) ? "application/octet-stream" : file.ContentType;

        await using Stream stream = file.OpenReadStream();
        await storage.PutAsync(key, stream, contentType, cancellationToken);

        logger.LogInformation("knowledge.file.uploaded FileId={FileId} WorkspaceId={WorkspaceId} ContentType={ContentType} Bytes={Bytes}",
            fileId, workspaceId, contentType, file.Length);

        return Ok(new FileUploadResponse(fileId, file.FileName, contentType, file.Length));
    }

    // ── Serve ──────────────────────────────────────────────────────────────

    [HttpGet("api/internal/knowledge/files/{id}")]
    [Authorize(Policy = ServiceScopes.PolicyName)]
    public async Task<IActionResult> Serve(string id, CancellationToken cancellationToken)
    {
        string tenantId = Tenant();
        string key = StorageKey(tenantId, id);

        logger.LogInformation("knowledge.file.serve FileId={FileId} TenantId={TenantId} Key={Key}", id, tenantId, key);

        StoredObjectInfo? info = await storage.StatAsync(key, cancellationToken);
        if (info is null)
        {
            logger.LogWarning("knowledge.file.serve.not_found FileId={FileId} TenantId={TenantId} Key={Key}", id, tenantId, key);
            return NotFound();
        }

        StoredObject? stored = await storage.GetAsync(key, cancellationToken);
        if (stored is null) return NotFound();

        return File(stored.Content, info.ContentType);
    }

    // ── Shared ─────────────────────────────────────────────────────────────

    private static string StorageKey(string tenantId, string fileId) => $"{KeyPrefix}/{tenantId}/{fileId}";

    private string Tenant() =>
        User.FindFirstValue(ServiceScopes.TenantClaim)
        ?? User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? User.FindFirstValue("sub")
        ?? throw new UnauthorizedException("The service token names no tenant.");

    public sealed record FileUploadResponse(string FileId, string FileName, string ContentType, long SizeBytes);
}
