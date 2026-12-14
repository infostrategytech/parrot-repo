using Parrot.Application.Contracts.Tools;
using Parrot.Domain.Entities;

namespace Parrot.Application.Tools;

/// <summary>
/// One tool's own part of connecting: its sign-in page, turning the code its provider sends back into a grant, and
/// the owner's choices before it's connected. ToolSetupService runs the rest the same way for every tool: the sealed
/// state, who may finish a sign-in, saving the grant and connecting.
/// </summary>
public interface IToolConnector
{
    /// <summary>The tool's id in ToolCatalog.</summary>
    string ToolId { get; }

    /// <summary>Why the tool can't be connected on this server (named in logs, never shown), or null when it can.</summary>
    string? Missing();

    /// <summary>Whether sign-in sends a PKCE challenge. Some providers refuse one (Cal.com).</summary>
    bool UsesPkce { get; }

    /// <summary>The provider's sign-in page. codeChallenge is set only when UsesPkce.</summary>
    string AuthorizeUrl(string state, string? codeChallenge);

    /// <summary>What the provider allowed, read from the code it sent back; null when it refused (logged here).
    /// verifier is set only when UsesPkce.</summary>
    Task<ToolGrant?> ExchangeAsync(string workspaceId, Guid connectionId, string code, string? verifier, CancellationToken ct);

    /// <summary>The settings to save with the owner's choices before connecting, or null when there's nothing to
    /// choose. Throws ValidationException when the sign-in isn't finished or the choice can't be used.</summary>
    string? Confirm(ToolConnection connection, IReadOnlyList<string>? selected);

    /// <summary>What the connect window shows from the account: the resources found, and whether it books in chat.</summary>
    (IReadOnlyList<ToolResourceResponse> Resources, bool BooksInChat) Describe(ToolConnection connection);
}

/// <summary>A finished sign-in: the account it's for, what the tool may do, the refresh token (stored encrypted)
/// and the tool's settings so far (still pending the owner's choices), if any.</summary>
public sealed record ToolGrant(string? AccountName, IReadOnlyList<string> Actions, string RefreshToken, string? SettingsJson);
