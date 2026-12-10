namespace Parrot.Application.Agents;

/// <summary>Who Parrot calls the AI service as: a workspace's owner, acting in that workspace.</summary>
public sealed record AiServiceIdentity(string OwnerUserId, string WorkspaceId);
