using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Filters;
using Parrot.Application.Auth;
using Parrot.Domain.Exceptions;

namespace Parrot.Api.Security;

/// <summary>
/// Runs before every signed-in request: refuses a token whose session has been signed out (from another device, a
/// password change, or a copied refresh token), so it stops working before it expires. Within
/// <see cref="AuthSessions.ActiveCheckCache"/> on other servers, at once on this one. A token from before sessions
/// (no sid) and service tokens aren't affected.
/// </summary>
public sealed class SessionActiveFilter(AuthSessions sessions) : IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        if (context.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any())
        {
            return;
        }

        System.Security.Claims.ClaimsPrincipal user = context.HttpContext.User;
        if (user.Identity?.IsAuthenticated != true || user.HasClaim(c => c.Type == ServiceScopes.ServiceClaim))
        {
            return;
        }

        if (user.SessionId() is { } id && !await sessions.IsActiveAsync(id))
        {
            throw new UnauthorizedException("You've been signed out on this device. Sign in again.");
        }
    }
}
