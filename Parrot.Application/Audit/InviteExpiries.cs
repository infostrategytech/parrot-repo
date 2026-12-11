using System.Security.Cryptography;
using System.Text;
using Parrot.Application.Teams;
using Parrot.Domain.Entities;

namespace Parrot.Application.Audit;

/// <summary>
/// Logs the team invites that ran out unanswered. Nothing happens at that moment for the log to see, so this looks
/// back over a window on a timer. Each one is logged once however often it's seen (its id comes from the invite and
/// when it ran out, so an invite sent again and left to run out again is a second event), at the time it ran out, as
/// done by yára.
/// </summary>
public sealed class InviteExpiries(ITeamRepository team, AuditTrail audit, TimeProvider clock)
{
    /// <summary>How far back each round looks: long enough to cover a server that was down for a while.</summary>
    public static readonly TimeSpan LookBack = TimeSpan.FromDays(3);

    public async Task<int> RecordDueAsync(CancellationToken ct = default)
    {
        DateTime now = clock.GetUtcNow().UtcDateTime;
        IReadOnlyList<TeamInvite> expired = await team.ListInvitesExpiredBetweenAsync(now - LookBack, now);
        foreach (TeamInvite invite in expired)
        {
            await audit.RecordImportedAsync(new AuditImport(
                EventId(invite),
                invite.ExpiresAt,
                WorkspaceId: null,
                OwnerId: invite.OwnerId,
                ActorUserId: null,
                Action: AuditActions.TeamInviteExpired,
                Subject: $"{invite.FullName} ({invite.Email})"), ct);
        }

        return expired.Count;
    }

    /// <summary>The same for the same invite running out at the same time.</summary>
    public static Guid EventId(TeamInvite invite)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{AuditActions.TeamInviteExpired}:{invite.Id:N}:{invite.ExpiresAt.Ticks}"));
        return new Guid(hash.AsSpan(0, 16));
    }
}
