using Parrot.Application.Teams;

namespace Parrot.Application.Tasks;

/// <summary>Someone who works tasks in the workspace, with their access there now.</summary>
public sealed record TaskTeammate(TaskPersonResponse Person, WorkspaceAccess Access);
