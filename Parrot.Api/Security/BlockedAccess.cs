using Microsoft.Extensions.Caching.Memory;
using Parrot.Application.Audit;
using Parrot.Application.Teams;

namespace Parrot.Api.Security;

/// <summary>
/// Logs a request the workspace checks refused (a permission the person's role doesn't have, a channel their access
/// doesn't reach, a business they were removed from) in that business's activity log, as the person who tried.
/// The same person trying the same thing again is logged once every <see cref="Quiet"/>: a screen that keeps asking
/// would otherwise fill the log. Never fails the request: the refusal goes out whatever happens here.
/// </summary>
public static class BlockedAccess
{
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(10);

    public static async Task RecordAsync(HttpContext http, string tried)
    {
        if (http.RequestServices is null)
        {
            return;
        }

        try
        {
            string? userId = http.User.UserId();
            string? workspaceId = http.User.WorkspaceId();
            if (userId is null || workspaceId is null)
            {
                return;
            }

            IMemoryCache? cache = http.RequestServices.GetService<IMemoryCache>();
            string key = $"audit:blocked:{workspaceId}:{userId}:{tried}";
            if (cache is not null)
            {
                if (cache.TryGetValue(key, out _))
                {
                    return;
                }

                cache.Set(key, true, Quiet);
            }

            if (http.RequestServices.GetService<IAuditTrail>() is { } audit)
            {
                await audit.RecordInWorkspaceAsync(workspaceId, userId, AuditActions.AccessBlocked, tried,
                    $"{http.Request.Method} {http.Request.Path}", ct: http.RequestAborted);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger(typeof(BlockedAccess))
                .LogWarning(ex, "audit.blocked_access_failed");
        }
    }

    /// <summary>What a permission lets someone do, as the role form names it.</summary>
    public static string Describe(string permission) => permission switch
    {
        WorkspacePermissions.TeamManage => "Manage the team",
        WorkspacePermissions.WorkspaceManage => "Manage the business",
        _ => WorkspacePermissions.Grantable.FirstOrDefault(p => p.Key == permission)?.Label ?? permission,
    };
}
