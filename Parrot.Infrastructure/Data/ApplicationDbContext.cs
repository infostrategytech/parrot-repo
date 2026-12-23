using System.Text.Json;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Parrot.Application.Models;
using Parrot.Application.Notifications;
using Parrot.Domain.Entities;
using Parrot.Domain.Enums;

namespace Parrot.Infrastructure.Data;

public class ApplicationDbContext : IdentityDbContext<ApplicationUser>
{
    public DbSet<Workspace> Workspaces => Set<Workspace>();

    public DbSet<WorkspaceGrant> WorkspaceGrants => Set<WorkspaceGrant>();

    public DbSet<TeamInvite> TeamInvites => Set<TeamInvite>();

    public DbSet<OwnerRole> OwnerRoles => Set<OwnerRole>();

    public DbSet<Agent> Agents => Set<Agent>();

    public DbSet<WhatsAppConnection> WhatsAppConnections => Set<WhatsAppConnection>();
    public DbSet<FacebookConnection> FacebookConnections => Set<FacebookConnection>();
    public DbSet<TikTokConnection> TikTokConnections => Set<TikTokConnection>();
    public DbSet<InstagramConnection> InstagramConnections => Set<InstagramConnection>();
    public DbSet<FeatureFlag> FeatureFlags => Set<FeatureFlag>();

    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<CustomerIdentity> CustomerIdentities => Set<CustomerIdentity>();
    public DbSet<CustomerLink> CustomerLinks => Set<CustomerLink>();

    public DbSet<WorkTask> WorkTasks => Set<WorkTask>();
    public DbSet<WorkTaskEvent> WorkTaskEvents => Set<WorkTaskEvent>();
    public DbSet<WorkTaskQuestion> WorkTaskQuestions => Set<WorkTaskQuestion>();

    public DbSet<PaymentOrder> PaymentOrders => Set<PaymentOrder>();
    public DbSet<AuthSession> AuthSessions => Set<AuthSession>();
    public DbSet<UserNotification> UserNotifications => Set<UserNotification>();

    /// <summary>The unique index on AuthSessions.PushToken, named so a clash on it can be told apart.</summary>
    public const string PushTokenUniqueConstraint = "UQ_AuthSessions_PushToken";
    public const string NotificationDedupeConstraint = "UQ_UserNotifications_Dedupe";
    public DbSet<TrustedDevice> TrustedDevices => Set<TrustedDevice>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<WorkspacePaymentSettings> WorkspacePaymentSettings => Set<WorkspacePaymentSettings>();
    public DbSet<WorkspaceWallet> WorkspaceWallets => Set<WorkspaceWallet>();
    public DbSet<WalletTransaction> WalletTransactions => Set<WalletTransaction>();

    /// <summary>The unique index on a ledger entry's reference: one entry per event.</summary>
    public const string WalletTransactionReferenceIndex = "UQ_WalletTransactions_Reference";

    public DbSet<BusinessSource> BusinessSources => Set<BusinessSource>();
    public DbSet<WorkspaceSourceState> WorkspaceSourceStates => Set<WorkspaceSourceState>();
    public DbSet<OutboxEvent> OutboxEvents => Set<OutboxEvent>();
    public DbSet<PaymentEventOutbox> PaymentEventOutbox => Set<PaymentEventOutbox>();

    public DbSet<ToolConnection> ToolConnections => Set<ToolConnection>();
    public DbSet<AgentBookingTool> AgentBookingTools => Set<AgentBookingTool>();
    public DbSet<CalendarEvent> CalendarEvents => Set<CalendarEvent>();

    // A task's payment as JSON: its state by name, so the column reads on its own.
    private static readonly JsonSerializerOptions TaskPaymentJson = new() { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
        : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<ApplicationUser>(entity =>
        {
            entity.Property(u => u.BusinessName).HasMaxLength(256).IsRequired(false);
            entity.Property(u => u.FirstName).HasMaxLength(80);
            entity.Property(u => u.LastName).HasMaxLength(80);
            entity.Property(u => u.LogoUrl).HasMaxLength(2048);
            entity.Property(u => u.PhoneDialCode).HasMaxLength(8);

            // Sign-in compares against both of the shapes a number is written
            // in. The national half alone identifies an account on its own — a
            // local number such as 08012345678 lands here — so it is unique
            // across the whole table, not merely within a country.
            //
            // The other half of the comparison, PhoneDialCode + PhoneNumber, is
            // an expression rather than a column, so it cannot be declared here.
            // Its unique index is created as raw SQL in the migration that adds
            // it; see AddPhoneNumberLoginIndexes.
            entity.HasIndex(u => u.PhoneNumber).IsUnique()
                .HasFilter("\"PhoneNumber\" IS NOT NULL");

            entity.Property(u => u.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
        });

        // The id is text like an Identity user id, which a tenant's first
        // workspace reuses, and like the owner columns that point at it.
        builder.Entity<Workspace>(entity =>
        {
            entity.HasKey(w => w.Id);
            entity.Property(w => w.OwnerId).IsRequired();
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(w => w.OwnerId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.Property(w => w.Name).HasMaxLength(256);
            entity.Property(w => w.LogoUrl).HasMaxLength(2048);
            entity.Property(w => w.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasIndex(w => w.OwnerId);
        });

        // An owner's team. A grant names one workspace, or none for all of the
        // owner's workspaces; each person holds at most one of each, which
        // takes two partial unique indexes because a plain one treats every
        // null workspace as different.
        builder.Entity<WorkspaceGrant>(entity =>
        {
            entity.HasKey(g => g.Id);
            entity.Property(g => g.OwnerId).IsRequired();
            entity.Property(g => g.UserId).IsRequired();
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(g => g.OwnerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(g => g.UserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Workspace>().WithMany().HasForeignKey(g => g.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            // A built-in role by id, or one of the owner's own: exactly one of the two.
            entity.Property(g => g.SystemRole).HasMaxLength(64);
            entity.HasOne<OwnerRole>().WithMany().HasForeignKey(g => g.CustomRoleId).OnDelete(DeleteBehavior.Restrict);
            entity.ToTable(t => t.HasCheckConstraint("CK_WorkspaceGrants_OneRole",
                "(\"SystemRole\" IS NULL) <> (\"CustomRoleId\" IS NULL)"));
            entity.Property(g => g.Channels).HasConversion(KeyListConverter, KeyListComparer).HasColumnType("text").IsRequired();
            entity.Property(g => g.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasIndex(g => new { g.OwnerId, g.UserId, g.WorkspaceId }).IsUnique()
                .HasFilter("\"WorkspaceId\" IS NOT NULL");
            entity.HasIndex(g => new { g.OwnerId, g.UserId }).IsUnique()
                .HasDatabaseName("IX_WorkspaceGrants_OwnerId_UserId_AllWorkspaces")
                .HasFilter("\"WorkspaceId\" IS NULL");
            entity.HasIndex(g => g.UserId);
        });

        // An owner's own roles. Restrict on the grants' side, so a role in use
        // cannot be deleted out from under the people holding it.
        builder.Entity<OwnerRole>(entity =>
        {
            entity.HasKey(r => r.Id);
            entity.Property(r => r.OwnerId).IsRequired();
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(r => r.OwnerId).OnDelete(DeleteBehavior.Restrict);
            entity.Property(r => r.Name).HasMaxLength(64).IsRequired();
            entity.Property(r => r.NormalizedName).HasMaxLength(64).IsRequired();
            entity.Property(r => r.Permissions).HasConversion(KeyListConverter, KeyListComparer).HasColumnType("text").IsRequired();
            entity.Property(r => r.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasIndex(r => new { r.OwnerId, r.NormalizedName }).IsUnique();
        });

        // The grants an invite will create are kept as one JSON document: they
        // are only ever read whole, and copied into WorkspaceGrants on accepting.
        builder.Entity<TeamInvite>(entity =>
        {
            entity.HasKey(i => i.Id);
            entity.Property(i => i.OwnerId).IsRequired();
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(i => i.OwnerId).OnDelete(DeleteBehavior.Restrict);
            entity.Property(i => i.Email).HasMaxLength(256).IsRequired();
            entity.Property(i => i.NormalizedEmail).HasMaxLength(256).IsRequired();
            entity.Property(i => i.FullName).HasMaxLength(80).IsRequired();
            entity.Property(i => i.TokenHash).HasMaxLength(64).IsRequired();
            entity.Property(i => i.InvitedByUserId).IsRequired();
            entity.Property(i => i.AcceptedByUserId);
            entity.Property(i => i.Grants)
                .HasConversion(
                    grants => JsonSerializer.Serialize(grants, (JsonSerializerOptions?)null),
                    json => JsonSerializer.Deserialize<List<GrantSpec>>(json, (JsonSerializerOptions?)null) ?? new List<GrantSpec>(),
                    new ValueComparer<List<GrantSpec>>(
                        (left, right) => JsonSerializer.Serialize(left, (JsonSerializerOptions?)null) == JsonSerializer.Serialize(right, (JsonSerializerOptions?)null),
                        grants => JsonSerializer.Serialize(grants, (JsonSerializerOptions?)null).GetHashCode(),
                        grants => JsonSerializer.Deserialize<List<GrantSpec>>(JsonSerializer.Serialize(grants, (JsonSerializerOptions?)null), (JsonSerializerOptions?)null)!))
                .HasColumnType("jsonb")
                .IsRequired();
            entity.Property(i => i.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasIndex(i => i.TokenHash).IsUnique();
            entity.HasIndex(i => new { i.OwnerId, i.NormalizedEmail });
        });

        builder.Entity<FeatureFlag>(entity =>
        {
            entity.HasKey(f => f.Key);
            entity.Property(f => f.Key).HasMaxLength(128);
            entity.Property(f => f.Note).HasMaxLength(512);
            entity.Property(f => f.UpdatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
        });

        builder.Entity<Agent>(entity =>
        {
            entity.HasKey(a => a.Id);
            entity.Property(a => a.Name).HasMaxLength(256).IsRequired();
            entity.Property(a => a.Description).HasMaxLength(2000).IsRequired();
            entity.Property(a => a.MascotUrl).HasMaxLength(2048).IsRequired();
            entity.Property(a => a.WorkspaceId).IsRequired();
            entity.Property(a => a.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasIndex(a => a.WorkspaceId);

            // The channel keys as one comma-separated text column: a handful
            // of short words per agent, read whole and matched in memory. The
            // comparer tells the change tracker when the list changed in place.
            entity.Property(a => a.Channels)
                .HasConversion(
                    channels => string.Join(',', channels),
                    column => column.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                    new ValueComparer<List<string>>(
                        (left, right) => (left ?? new List<string>()).SequenceEqual(right ?? new List<string>()),
                        channels => channels.Aggregate(0, (hash, channel) => HashCode.Combine(hash, channel.GetHashCode())),
                        channels => channels.ToList()))
                .HasColumnType("text")
                .IsRequired();

            // The settings as a JSON document, so the orchestrator's shape
            // is stored as it is and the column can be queried if ever needed.
            entity.Property(a => a.SettingsJson).HasColumnType("jsonb").IsRequired();
            entity.Property(a => a.Version).HasDefaultValue(1);
        });

        // A connection belongs to a workspace. A tenant's first workspace has
        // the user's id, so rows from before workspaces still point right.
        builder.Entity<WhatsAppConnection>(entity =>
        {
            entity.HasKey(c => c.Id);
            entity.Property(c => c.WorkspaceId).IsRequired();
            entity.HasOne<Workspace>().WithMany().HasForeignKey(c => c.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.Property(c => c.Name).HasMaxLength(128).IsRequired();
            entity.Property(c => c.WebhookIdentifier).HasMaxLength(64).IsRequired();
            entity.Property(c => c.VerifyTokenEncrypted).IsRequired();
            entity.Property(c => c.WhatsAppBusinessAccountId).HasMaxLength(64);
            entity.Property(c => c.PhoneNumberId).HasMaxLength(64);
            entity.Property(c => c.DisplayPhoneNumber).HasMaxLength(32);
            entity.Property(c => c.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(c => c.UpdatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Ignore(c => c.SetupStatus);
            entity.HasIndex(c => c.WebhookIdentifier).IsUnique();
            entity.HasIndex(c => c.WorkspaceId);
            entity.HasIndex(c => c.PhoneNumberId).IsUnique()
                .HasFilter("\"PhoneNumberId\" IS NOT NULL AND \"DisabledAt\" IS NULL");
        });

        builder.Entity<FacebookConnection>(entity =>
        {
            entity.HasKey(c => c.Id);
            entity.Property(c => c.WorkspaceId).IsRequired();
            entity.HasOne<Workspace>().WithMany().HasForeignKey(c => c.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.Property(c => c.WebhookIdentifier).HasMaxLength(64).IsRequired();
            entity.Property(c => c.VerifyTokenEncrypted).IsRequired();
            entity.Property(c => c.PageId).HasMaxLength(64);
            entity.Property(c => c.PageName).HasMaxLength(128);
            entity.Property(c => c.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(c => c.UpdatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasIndex(c => c.WebhookIdentifier).IsUnique();
            entity.HasIndex(c => c.WorkspaceId).IsUnique()
                .HasFilter("\"DisabledAt\" IS NULL");
            entity.HasIndex(c => c.PageId).IsUnique()
                .HasFilter("\"PageId\" IS NOT NULL AND \"DisabledAt\" IS NULL");
        });

        builder.Entity<TikTokConnection>(entity =>
        {
            entity.HasKey(c => c.Id);
            entity.Property(c => c.WorkspaceId).IsRequired();
            entity.HasOne<Workspace>().WithMany().HasForeignKey(c => c.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.Property(c => c.WebhookIdentifier).HasMaxLength(64).IsRequired();
            entity.Property(c => c.AppId).HasMaxLength(64).IsRequired();
            entity.Property(c => c.AppSecretEncrypted).IsRequired();
            entity.Property(c => c.TikTokOpenId).HasMaxLength(128);
            entity.Property(c => c.DisplayName).HasMaxLength(128);
            entity.Property(c => c.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(c => c.UpdatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasIndex(c => c.WebhookIdentifier).IsUnique();
            entity.HasIndex(c => c.WorkspaceId).IsUnique()
                .HasFilter("\"DisabledAt\" IS NULL");
            entity.HasIndex(c => c.TikTokOpenId).IsUnique()
                .HasFilter("\"TikTokOpenId\" IS NOT NULL AND \"DisabledAt\" IS NULL");
        });

        builder.Entity<InstagramConnection>(entity =>
        {
            entity.HasKey(c => c.Id);
            entity.Property(c => c.WorkspaceId).IsRequired();
            entity.HasOne<Workspace>().WithMany().HasForeignKey(c => c.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.Property(c => c.WebhookIdentifier).HasMaxLength(64).IsRequired();
            entity.Property(c => c.VerifyTokenEncrypted).IsRequired();
            entity.Property(c => c.AccountId).HasMaxLength(64);
            entity.Property(c => c.Username).HasMaxLength(64);
            entity.Property(c => c.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(c => c.UpdatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasIndex(c => c.WebhookIdentifier).IsUnique();
            // One active Instagram connection per user, and one per Instagram account across Parrot.
            entity.HasIndex(c => c.WorkspaceId).IsUnique()
                .HasFilter("\"DisabledAt\" IS NULL");
            entity.HasIndex(c => c.AccountId).IsUnique()
                .HasFilter("\"AccountId\" IS NOT NULL AND \"DisabledAt\" IS NULL");
        });

        builder.Entity<Customer>(entity =>
        {
            entity.HasKey(c => c.Id);
            entity.Property(c => c.WorkspaceId).IsRequired();
            entity.HasOne<Workspace>().WithMany().HasForeignKey(c => c.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.Property(c => c.Name).HasMaxLength(256).IsRequired();
            entity.Property(c => c.Email).HasMaxLength(256);
            entity.Property(c => c.Stage).HasMaxLength(64).IsRequired().HasDefaultValue("Customer");
            entity.Property(c => c.LastSeenChannel).HasMaxLength(32);
            entity.Property(c => c.Phone).HasMaxLength(32);
            entity.Property(c => c.ChannelPlatform).HasMaxLength(32);
            entity.Property(c => c.ChannelIdentifier).HasMaxLength(256);
            entity.Property(c => c.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");

            // Tags stored as a comma-separated text column, same pattern as Agent.Channels.
            ValueComparer<List<string>> listComparer = new(
                (left, right) => (left ?? new List<string>()).SequenceEqual(right ?? new List<string>()),
                tags => tags.Aggregate(0, (hash, tag) => HashCode.Combine(hash, tag.GetHashCode())),
                tags => tags.ToList());
            entity.Property(c => c.Tags)
                .HasConversion(
                    tags => string.Join(',', tags),
                    col => col.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                    listComparer)
                .HasColumnType("text")
                .IsRequired()
                .HasDefaultValueSql("''");

            entity.HasIndex(c => c.WorkspaceId);
            entity.HasMany(c => c.Identities).WithOne(i => i.Customer).HasForeignKey(i => i.CustomerId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(c => c.Links).WithOne(l => l.PrimaryCustomer).HasForeignKey(l => l.PrimaryCustomerId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<CustomerLink>(entity =>
        {
            entity.HasKey(l => l.Id);
            entity.Property(l => l.WorkspaceId).HasMaxLength(450).IsRequired();
            entity.HasOne(l => l.LinkedCustomer).WithMany().HasForeignKey(l => l.LinkedCustomerId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.Property(l => l.LinkedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            // Each customer can be the linked (non-primary) side of at most one link.
            entity.HasIndex(l => l.LinkedCustomerId).IsUnique();
            entity.HasIndex(l => l.PrimaryCustomerId);
        });

        builder.Entity<CustomerIdentity>(entity =>
        {
            entity.HasKey(i => i.Id);
            entity.Property(i => i.Platform).HasMaxLength(32).IsRequired();
            entity.Property(i => i.Sender).HasMaxLength(128).IsRequired();
            entity.Property(i => i.Username).HasMaxLength(128);
            entity.Property(i => i.LinkedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");

            // The primary deduplication guard: one row per (connection, sender) pair.
            entity.HasIndex(i => new { i.ConnectionId, i.Sender }).IsUnique();
            entity.HasIndex(i => i.CustomerId);
        });

        // A workspace's tasks, numbered 1 up within it. Kind and state are kept
        // by name, so a value added later never shifts the ones stored.
        // Signed-in devices (AuthSessions). A refresh token is found by its hash, current or the one it replaced.
        builder.Entity<AuthSession>(entity =>
        {
            entity.HasKey(s => s.Id);
            entity.Property(s => s.UserId).HasMaxLength(450).IsRequired();
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.Property(s => s.WorkspaceId).HasMaxLength(450).IsRequired();
            entity.Property(s => s.Client).HasMaxLength(16).IsRequired();
            entity.Property(s => s.DeviceName).HasMaxLength(120);
            entity.Property(s => s.IpAddress).HasMaxLength(64);
            entity.Property(s => s.RefreshTokenHash).HasMaxLength(64).IsRequired();
            entity.Property(s => s.PreviousTokenHash).HasMaxLength(64);
            entity.Property(s => s.RevokedReason).HasMaxLength(32);
            entity.Property(s => s.PushToken).HasMaxLength(512);
            // One phone is one session: a push token is on one session at most (sessions without one don't clash).
            entity.HasIndex(s => s.PushToken).IsUnique().HasDatabaseName(PushTokenUniqueConstraint);
            entity.HasIndex(s => s.RefreshTokenHash).IsUnique().HasDatabaseName("UQ_AuthSessions_RefreshTokenHash");
            entity.HasIndex(s => s.PreviousTokenHash).HasDatabaseName("IX_AuthSessions_PreviousTokenHash");
            entity.HasIndex(s => new { s.UserId, s.RevokedAt }).HasDatabaseName("IX_AuthSessions_User");
        });

        // The bell: one notification per person per workspace. Type, group, kind and mark are kept by name; one event
        // notifies a person once (DedupeKey, unique per person where given).
        builder.Entity<UserNotification>(entity =>
        {
            entity.HasKey(n => n.Id);
            entity.Property(n => n.WorkspaceId).HasMaxLength(450).IsRequired();
            entity.Property(n => n.UserId).HasMaxLength(450).IsRequired();
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(n => n.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.Property(n => n.Type).HasMaxLength(UserNotificationLimits.Type).IsRequired();
            entity.Property(n => n.Group).HasMaxLength(32).IsRequired();
            entity.Property(n => n.Kind).HasMaxLength(16).IsRequired();
            entity.Property(n => n.Mark).HasMaxLength(32).IsRequired();
            entity.Property(n => n.Text).HasMaxLength(UserNotificationLimits.Text).IsRequired();
            entity.Property(n => n.Detail).HasMaxLength(UserNotificationLimits.Detail);
            entity.Property(n => n.Place).HasMaxLength(UserNotificationLimits.Place).IsRequired();
            entity.Property(n => n.Href).HasMaxLength(UserNotificationLimits.Href);
            entity.Property(n => n.SubjectId).HasMaxLength(UserNotificationLimits.SubjectId);
            entity.Property(n => n.DedupeKey).HasMaxLength(UserNotificationLimits.DedupeKey);
            entity.Property(n => n.AgentId).HasMaxLength(UserNotificationLimits.AgentId);
            entity.Property(n => n.AgentName).HasMaxLength(UserNotificationLimits.AgentName);
            entity.Property(n => n.Resolution).HasMaxLength(32);
            entity.Property(n => n.ResolvedNote).HasMaxLength(UserNotificationLimits.Detail);
            entity.HasIndex(n => new { n.UserId, n.WorkspaceId, n.CreatedAt }).HasDatabaseName("IX_UserNotifications_Feed");
            entity.HasIndex(n => new { n.WorkspaceId, n.Type, n.SubjectId }).HasDatabaseName("IX_UserNotifications_Subject");
            entity.HasIndex(n => new { n.UserId, n.DedupeKey }).IsUnique().HasDatabaseName(NotificationDedupeConstraint);
        });

        // Phones with fingerprint log-in on (TrustedDevices). Found by id; the secret is kept only as a hash.
        builder.Entity<TrustedDevice>(entity =>
        {
            entity.HasKey(d => d.Id);
            entity.Property(d => d.UserId).HasMaxLength(450).IsRequired();
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.Property(d => d.DeviceName).HasMaxLength(120);
            entity.Property(d => d.SecretHash).HasMaxLength(64).IsRequired();
            entity.Property(d => d.RevokedReason).HasMaxLength(32);
            entity.HasIndex(d => new { d.UserId, d.RevokedAt }).HasDatabaseName("IX_TrustedDevices_User");
        });

        // The activity log (AuditEvent): append-only, read newest first per business, filtered by who did it.
        builder.Entity<AuditEvent>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Sequence).UseIdentityAlwaysColumn();
            entity.Property(e => e.OwnerId).HasMaxLength(450).IsRequired();
            entity.Property(e => e.WorkspaceId).HasMaxLength(450);
            entity.Property(e => e.ActorKind).HasMaxLength(16).IsRequired();
            entity.Property(e => e.ActorId).HasMaxLength(450);
            entity.Property(e => e.ActorName).HasMaxLength(200).IsRequired();
            entity.Property(e => e.ActorRole).HasMaxLength(100);
            entity.Property(e => e.Action).HasMaxLength(64).IsRequired();
            entity.Property(e => e.Subject).HasMaxLength(300);
            entity.Property(e => e.Detail).HasMaxLength(200);
            entity.Property(e => e.ChangesJson).HasColumnType("jsonb");
            entity.Property(e => e.Link).HasMaxLength(300);
            entity.Property(e => e.Client).HasMaxLength(16).IsRequired();
            entity.Property(e => e.Device).HasMaxLength(120);
            entity.HasIndex(e => new { e.OwnerId, e.OccurredAt, e.Sequence }).IsDescending(false, true, true).HasDatabaseName("IX_AuditEvents_Owner_Time");
            entity.HasIndex(e => new { e.OwnerId, e.ActorId }).HasDatabaseName("IX_AuditEvents_Owner_Actor");
        });

        builder.Entity<WorkTask>(entity =>
        {
            entity.HasKey(t => t.Id);
            entity.Property(t => t.Id).ValueGeneratedNever();
            entity.Property(t => t.WorkspaceId).IsRequired();
            entity.HasOne<Workspace>().WithMany().HasForeignKey(t => t.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.Property(t => t.Kind).HasConversion<string>().HasMaxLength(32);
            entity.Property(t => t.State).HasConversion<string>().HasMaxLength(32);
            entity.Property(t => t.Title).HasMaxLength(200).IsRequired();
            entity.Property(t => t.Summary).HasMaxLength(2000);
            entity.Property(t => t.CustomerName).HasMaxLength(120);
            entity.Property(t => t.CustomerChannel).HasMaxLength(32);
            entity.Property(t => t.CustomerContact).HasMaxLength(64);
            entity.Property(t => t.CustomerSender).HasMaxLength(256);
            entity.Property(t => t.Address).HasMaxLength(160);
            entity.Property(t => t.RaisedBy).HasMaxLength(256).IsRequired();
            entity.Property(t => t.RaisedById).HasMaxLength(64);
            entity.Property(t => t.RaisedInMessageId).HasMaxLength(256);
            entity.Property(t => t.AssigneeId).HasMaxLength(64);
            entity.Property(t => t.AssigneeName).HasMaxLength(256);
            entity.Property(t => t.Total).HasPrecision(18, 2);
            entity.Ignore(t => t.IsClosed);

            // The lines are copied in and only ever read whole, so one JSON document.
            entity.Property(t => t.Lines)
                .HasConversion(
                    lines => JsonSerializer.Serialize(lines, (JsonSerializerOptions?)null),
                    json => JsonSerializer.Deserialize<List<WorkTaskLine>>(json, (JsonSerializerOptions?)null) ?? new List<WorkTaskLine>(),
                    new ValueComparer<List<WorkTaskLine>>(
                        (left, right) => (left ?? new List<WorkTaskLine>()).SequenceEqual(right ?? new List<WorkTaskLine>()),
                        lines => lines.Aggregate(0, (hash, line) => HashCode.Combine(hash, line.GetHashCode())),
                        lines => lines.ToList()))
                .HasColumnType("jsonb")
                .IsRequired();

            entity.Property(t => t.Stage).HasMaxLength(WorkTaskStages.MaxCode);

            // Copied in once and only ever read whole, so one JSON document like the lines.
            entity.Property(t => t.Payment)
                .HasConversion(
                    payment => payment == null ? null : JsonSerializer.Serialize(payment, TaskPaymentJson),
                    json => json == null ? null : JsonSerializer.Deserialize<WorkTaskPayment>(json, TaskPaymentJson))
                .HasColumnType("jsonb");

            entity.HasIndex(t => new { t.WorkspaceId, t.Number }).IsUnique();
            entity.HasIndex(t => new { t.WorkspaceId, t.State });
            entity.HasIndex(t => new { t.ConnectionId, t.CustomerSender });
            entity.HasMany(t => t.History).WithOne().HasForeignKey(e => e.TaskId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<WorkTaskEvent>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Action).HasMaxLength(32).IsRequired();
            entity.Property(e => e.Who).HasMaxLength(256).IsRequired();
            entity.Property(e => e.WhoId).HasMaxLength(64);
            entity.Property(e => e.Value).HasMaxLength(256);
            entity.Property(e => e.TargetId).HasMaxLength(64);
            entity.Property(e => e.Note).HasMaxLength(1000);
            entity.HasIndex(e => e.TaskId);
        });

        builder.Entity<WorkTaskQuestion>(entity =>
        {
            entity.HasKey(q => q.Id);
            entity.Property(q => q.Id).ValueGeneratedNever();
            entity.Property(q => q.WorkspaceId).IsRequired();
            entity.HasOne<WorkTask>().WithMany().HasForeignKey(q => q.TaskId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.Property(q => q.Text).HasMaxLength(1000).IsRequired();
            entity.Property(q => q.Answer).HasMaxLength(1000);
            entity.Property(q => q.AskedById).HasMaxLength(64).IsRequired();
            entity.Property(q => q.AskedByName).HasMaxLength(256).IsRequired();
            entity.Property(q => q.AskedOfId).HasMaxLength(64).IsRequired();
            entity.Property(q => q.AskedOfName).HasMaxLength(256).IsRequired();
            entity.Property(q => q.ClosedById).HasMaxLength(64);
            // A screen that read an older revision can't overwrite a newer one.
            entity.Property(q => q.Revision).IsConcurrencyToken();
            entity.Ignore(q => q.IsClosed);
            entity.Ignore(q => q.IsAnswered);

            entity.HasIndex(q => new { q.WorkspaceId, q.AskRequestId }).IsUnique();
            // One open question at a time from one person to another about a task.
            entity.HasIndex(q => new { q.TaskId, q.AskedById, q.AskedOfId }).IsUnique()
                .HasFilter("\"ClosedAt\" IS NULL")
                .HasDatabaseName("IX_WorkTaskQuestions_OneOpen");
            entity.HasIndex(q => new { q.WorkspaceId, q.AskedOfId, q.ClosedAt });
            entity.HasIndex(q => new { q.WorkspaceId, q.AskedById, q.ClosedAt });
        });

        // A payment link's order: priced from the catalog when the link was made, kept in kobo.
        builder.Entity<PaymentOrder>(entity =>
        {
            entity.HasKey(o => o.Id);
            entity.Property(o => o.Id).ValueGeneratedNever();
            entity.Property(o => o.WorkspaceId).IsRequired().HasMaxLength(450);
            entity.HasOne<Workspace>().WithMany().HasForeignKey(o => o.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.Property(o => o.AgentId).HasMaxLength(64);
            entity.Property(o => o.CustomerSender).HasMaxLength(256).IsRequired();
            entity.Property(o => o.CustomerName).HasMaxLength(120);
            entity.Property(o => o.CustomerEmail).HasMaxLength(254);
            entity.Property(o => o.CustomerPhone).HasMaxLength(32);
            entity.Property(o => o.Note).HasMaxLength(500);
            entity.Property(o => o.Reference).HasMaxLength(64).IsRequired();
            entity.Property(o => o.IdempotencyKey).HasMaxLength(100).IsRequired();
            entity.Property(o => o.LinkCode).HasMaxLength(16);
            entity.Property(o => o.LastChangeKey).HasMaxLength(100);
            entity.Property(o => o.Status).HasConversion<string>().HasMaxLength(32);
            entity.Property(o => o.Currency).HasMaxLength(3).IsRequired();
            entity.Property(o => o.Provider).HasMaxLength(32).IsRequired();
            // Accelerate's session token is a long JWT, so no limit.
            entity.Property(o => o.ProviderSessionId);
            entity.Property(o => o.PaymentUrl).HasMaxLength(4096);
            entity.Property(o => o.FailureReason).HasMaxLength(500);
            entity.Property(o => o.ProviderTransactionId).HasMaxLength(256);
            entity.Property(o => o.AttentionReason).HasMaxLength(1000);
            entity.Property(o => o.HoldMode).HasConversion<string>().HasMaxLength(32);
            entity.Ignore(o => o.IsPaid);
            entity.Ignore(o => o.RemainingMinor);
            entity.Property(o => o.Instalment).HasConversion<string>().HasMaxLength(16);

            // The lines are copied in and only ever read whole, so one JSON document.
            entity.Property(o => o.Lines)
                .HasConversion(
                    lines => JsonSerializer.Serialize(lines, (JsonSerializerOptions?)null),
                    json => JsonSerializer.Deserialize<List<PaymentOrderLine>>(json, (JsonSerializerOptions?)null) ?? new List<PaymentOrderLine>(),
                    new ValueComparer<List<PaymentOrderLine>>(
                        (left, right) => (left ?? new List<PaymentOrderLine>()).SequenceEqual(right ?? new List<PaymentOrderLine>()),
                        lines => lines.Aggregate(0, (hash, line) => HashCode.Combine(hash, line.GetHashCode())),
                        lines => lines.ToList()))
                .HasColumnType("jsonb")
                .IsRequired();

            // The provider sends the reference back with the payment; it finds exactly one order.
            entity.HasIndex(o => o.Reference).IsUnique().HasDatabaseName("UQ_PaymentOrders_Reference");
            // A checkout link's short code finds exactly one order, whichever workspace it's in.
            entity.HasIndex(o => o.LinkCode).IsUnique().HasDatabaseName("UQ_PaymentOrders_LinkCode");
            entity.HasIndex(o => new { o.WorkspaceId, o.IdempotencyKey }).IsUnique()
                .HasDatabaseName(Parrot.Infrastructure.Payments.EfPaymentOrderRepository.IdempotencyIndex);
            entity.HasIndex(o => new { o.WorkspaceId, o.ConnectionId, o.CustomerSender, o.Status })
                .HasDatabaseName("IX_PaymentOrders_Conversation");
            // The sweep finds pending orders whose time is up.
            entity.HasIndex(o => new { o.Status, o.ExpiresAt }).HasDatabaseName("IX_PaymentOrders_Status_ExpiresAt");
            // A deposit finds its rest; the rest-due job finds deposits whose rest is coming due; a moved booking finds its orders.
            entity.HasIndex(o => o.ParentOrderId).HasDatabaseName("IX_PaymentOrders_ParentOrderId");
            entity.HasIndex(o => new { o.Instalment, o.RestDueAt }).HasDatabaseName("IX_PaymentOrders_Instalment_RestDueAt");
            // The sweep's look for held slots to give back: expired orders whose slot isn't dealt with yet.
            entity.HasIndex(o => o.Status)
                .HasFilter("\"SlotHeldUntil\" IS NOT NULL AND \"SlotReleasedAt\" IS NULL")
                .HasDatabaseName("IX_PaymentOrders_SlotsToRelease");
            entity.HasIndex(o => o.AppointmentId).HasDatabaseName("IX_PaymentOrders_AppointmentId");
        });

        // A workspace's checkout settings: one row per workspace, made when the business first saves.
        // One wallet per workspace, keyed by it and gone with it. A balance below zero is refused here
        // as well as in code, so no bug can leave a business owing money it never had.
        builder.Entity<WorkspaceWallet>(entity =>
        {
            entity.HasKey(w => w.WorkspaceId);
            entity.Property(w => w.WorkspaceId).HasMaxLength(450);
            entity.HasOne<Workspace>().WithOne().HasForeignKey<WorkspaceWallet>(w => w.WorkspaceId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.Property(w => w.Currency).HasMaxLength(3).IsRequired();
            entity.Property(w => w.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.ToTable(t => t.HasCheckConstraint("CK_WorkspaceWallets_BalanceMinor", "\"BalanceMinor\" >= 0"));
        });

        // A wallet's ledger: added to, never changed. The reference is unique across every wallet, so one event
        // (an order's payment) is only ever counted once.
        builder.Entity<WalletTransaction>(entity =>
        {
            entity.HasKey(t => t.Id);
            entity.Property(t => t.Id).ValueGeneratedNever();
            entity.Property(t => t.WorkspaceId).IsRequired().HasMaxLength(450);
            entity.HasOne<WorkspaceWallet>().WithMany().HasForeignKey(t => t.WorkspaceId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.Property(t => t.Type).HasConversion<string>().HasMaxLength(16);
            entity.Property(t => t.Status).HasConversion<string>().HasMaxLength(16);
            entity.Property(t => t.ActionBy).HasMaxLength(450).IsRequired();
            entity.Property(t => t.Kind).HasConversion<string>().HasMaxLength(32);
            entity.Property(t => t.Currency).HasMaxLength(3).IsRequired();
            entity.Property(t => t.Reference).HasMaxLength(128).IsRequired();
            entity.Property(t => t.ProviderTransactionId).HasMaxLength(256);
            entity.Property(t => t.Description).HasMaxLength(500).IsRequired();
            entity.Property(t => t.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasIndex(t => t.Reference).IsUnique().HasDatabaseName(WalletTransactionReferenceIndex);
            entity.HasIndex(t => new { t.WorkspaceId, t.CreatedAt }).HasDatabaseName("IX_WalletTransactions_Workspace_CreatedAt");
            entity.ToTable(t =>
            {
                t.HasCheckConstraint("CK_WalletTransactions_AmountMinor", "\"AmountMinor\" > 0");
                t.HasCheckConstraint("CK_WalletTransactions_BalanceAfterMinor", "\"BalanceAfterMinor\" >= 0");
            });
        });

        builder.Entity<WorkspacePaymentSettings>(entity =>
        {
            entity.HasKey(s => s.WorkspaceId);
            entity.Property(s => s.WorkspaceId).HasMaxLength(450);
            entity.HasOne<Workspace>().WithOne().HasForeignKey<WorkspacePaymentSettings>(s => s.WorkspaceId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.Property(s => s.HoldMode).HasConversion<string>().HasMaxLength(32);
            entity.Property(s => s.PriceChangeRule).HasConversion<string>().HasMaxLength(32);
            entity.Property(s => s.UpdatedBy).HasMaxLength(450);
            entity.ToTable(t =>
            {
                t.HasCheckConstraint("CK_WorkspacePaymentSettings_CheckoutMinutes", "\"CheckoutMinutes\" BETWEEN 5 AND 1440");
                t.HasCheckConstraint("CK_WorkspacePaymentSettings_PaymentMinutes", "\"PaymentMinutes\" BETWEEN 5 AND 120");
                t.HasCheckConstraint("CK_WorkspacePaymentSettings_BookingHoldMinutes",
                    "\"BookingHoldMinutes\" IS NULL OR (\"BookingHoldMinutes\" BETWEEN 5 AND 120 AND \"BookingHoldMinutes\" <= \"CheckoutMinutes\")");
            });
        });

        // An app a workspace connected for its agents (Google Calendar, …): one per tool per workspace.
        builder.Entity<ToolConnection>(entity =>
        {
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Id).ValueGeneratedNever();
            entity.Property(c => c.WorkspaceId).IsRequired().HasMaxLength(450);
            entity.HasOne<Workspace>().WithMany().HasForeignKey(c => c.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.Property(c => c.ToolId).IsRequired().HasMaxLength(64);
            entity.Property(c => c.Status).HasConversion<string>().HasMaxLength(32);
            entity.Property(c => c.AccountName).HasMaxLength(320);
            // Encrypted with Data Protection, so a long text column.
            entity.Property(c => c.RefreshTokenEncrypted);
            entity.Property(c => c.ConnectedBy).HasMaxLength(450);
            entity.Property(c => c.GrantedActions).HasConversion(KeyListConverter, KeyListComparer).HasColumnType("text").IsRequired();
            entity.Property(c => c.SettingsJson).HasColumnType("text");
            entity.HasIndex(c => new { c.WorkspaceId, c.ToolId }).IsUnique().HasDatabaseName("UQ_ToolConnections_Workspace_Tool");
        });

        // The booking tool each agent books through: the AI service knows only that it has bookings. One row per agent.
        builder.Entity<AgentBookingTool>(entity =>
        {
            entity.HasKey(t => new { t.WorkspaceId, t.AgentId });
            entity.Property(t => t.WorkspaceId).HasMaxLength(450);
            entity.HasOne<Workspace>().WithMany().HasForeignKey(t => t.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.Property(t => t.AgentId).HasMaxLength(128);
            entity.Property(t => t.ToolId).IsRequired().HasMaxLength(64);
        });

        // An event the team added to the workspace's Google Calendar from a conversation. The notes stay in Google.
        builder.Entity<CalendarEvent>(entity =>
        {
            entity.HasKey(e => new { e.WorkspaceId, e.Id });
            entity.Property(e => e.WorkspaceId).HasMaxLength(450);
            entity.HasOne<Workspace>().WithMany().HasForeignKey(e => e.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.Property(e => e.CustomerSender).HasMaxLength(256).IsRequired();
            entity.Property(e => e.Title).HasMaxLength(200).IsRequired();
            entity.Property(e => e.TimeZone).HasMaxLength(64).IsRequired();
            entity.Property(e => e.Link).HasMaxLength(2048);
            entity.Property(e => e.CreatedBy).HasMaxLength(450);
            entity.Property(e => e.ToolId).HasMaxLength(64);
            entity.Property(e => e.ExternalId).HasMaxLength(128);
        });

        // One row per independently identifiable business resource on a connected channel.
        // Soft-ref to the connection (no FK — connection entities share no base table).
        builder.Entity<BusinessSource>(entity =>
        {
            entity.HasKey(s => s.Id);
            entity.Property(s => s.WorkspaceId).IsRequired().HasMaxLength(450);
            entity.HasOne<Workspace>().WithMany().HasForeignKey(s => s.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.Property(s => s.Channel).HasConversion<int>();
            entity.Property(s => s.Kind).HasConversion<int>();
            entity.Property(s => s.ExternalId).IsRequired().HasMaxLength(256);
            entity.Property(s => s.DisplayName).HasMaxLength(512);
            entity.Property(s => s.Handle).HasMaxLength(256);
            entity.Property(s => s.Url).HasMaxLength(2048);
            entity.Property(s => s.Text).HasColumnType("text");
            entity.Property(s => s.MetadataSyncStatus).HasConversion<int>();
            entity.Property(s => s.MetadataSyncTrigger).HasConversion<int>();
            entity.Property(s => s.LastMetadataSyncError).HasMaxLength(2000);
            entity.Property(s => s.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(s => s.UpdatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");

            // Idempotent upsert: reconnecting the same provider resource reuses this row.
            entity.HasIndex(s => new { s.WorkspaceId, s.Channel, s.Kind, s.ExternalId })
                .IsUnique()
                .HasDatabaseName("UQ_BusinessSources_Identity");

            entity.HasIndex(s => new { s.WorkspaceId, s.IsActive })
                .HasDatabaseName("IX_BusinessSources_Workspace_Active");

            entity.HasIndex(s => s.AuthorizationConnectionId)
                .HasDatabaseName("IX_BusinessSources_Connection");
        });

        // One row per workspace; holds the monotonically increasing snapshot version.
        builder.Entity<WorkspaceSourceState>(entity =>
        {
            entity.HasKey(s => s.WorkspaceId);
            entity.Property(s => s.WorkspaceId).HasMaxLength(450);
            entity.Property(s => s.SnapshotVersion).HasColumnType("bigint");
            entity.Property(s => s.UpdatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
        });

        // Durable outbox for BusinessSourcesUpdated events. Kafka publish happens outside
        // the claim transaction; LockedUntil prevents double-publish across worker restarts.
        builder.Entity<OutboxEvent>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.WorkspaceId).IsRequired().HasMaxLength(450);
            entity.Property(e => e.Payload).IsRequired().HasColumnType("text");
            entity.Property(e => e.LastError).HasMaxLength(2000);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");

            // Worker poll: unpublished rows with no active lock and retry time reached.
            entity.HasIndex(e => e.NextAttemptAt)
                .HasFilter("\"PublishedAt\" IS NULL")
                .HasDatabaseName("IX_OutboxEvents_Eligible");
        });

        // Payment events for payment.events, written with the payment they describe. The id is the event id,
        // made from the order and the type, so the key stops a second event for the same order.
        builder.Entity<PaymentEventOutbox>(entity =>
        {
            entity.ToTable("PaymentEventOutbox");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.WorkspaceId).IsRequired().HasMaxLength(450);
            entity.Property(e => e.Type).IsRequired().HasMaxLength(64);
            entity.Property(e => e.Key).IsRequired().HasMaxLength(512);
            entity.Property(e => e.Payload).IsRequired().HasColumnType("text");
            entity.Property(e => e.LastError).HasMaxLength(2000);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasIndex(e => e.OrderId);
            entity.HasIndex(e => e.NextAttemptAt)
                .HasFilter("\"PublishedAt\" IS NULL")
                .HasDatabaseName("IX_PaymentEventOutbox_Eligible");
        });
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        UpdateConnectionTimestamps();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        UpdateConnectionTimestamps();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void UpdateConnectionTimestamps()
    {
        DateTime now = DateTime.UtcNow;
        foreach (EntityEntry<WhatsAppConnection> entry in ChangeTracker.Entries<WhatsAppConnection>())
        {
            if (entry.State == EntityState.Added)
            {
                entry.Entity.CreatedAt = now;
                entry.Entity.UpdatedAt = now;
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Entity.UpdatedAt = now;
            }
        }

        foreach (EntityEntry<BusinessSource> entry in ChangeTracker.Entries<BusinessSource>())
        {
            if (entry.State == EntityState.Added)
            {
                entry.Entity.CreatedAt = now;
                entry.Entity.UpdatedAt = now;
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Entity.UpdatedAt = now;
            }
        }

        foreach (EntityEntry<WorkspaceSourceState> entry in ChangeTracker.Entries<WorkspaceSourceState>())
        {
            if (entry.State == EntityState.Added || entry.State == EntityState.Modified)
            {
                entry.Entity.UpdatedAt = now;
            }
        }

        foreach (EntityEntry<OutboxEvent> entry in ChangeTracker.Entries<OutboxEvent>())
        {
            if (entry.State == EntityState.Added)
            {
                entry.Entity.CreatedAt = now;
            }
        }
    }

    // Short keys kept as one comma-separated text column, like Agent.Channels.
    private static readonly Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<List<string>, string> KeyListConverter = new(
        keys => string.Join(',', keys),
        column => column.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList());

    private static readonly ValueComparer<List<string>> KeyListComparer = new(
        (left, right) => (left ?? new List<string>()).SequenceEqual(right ?? new List<string>()),
        keys => keys.Aggregate(0, (hash, key) => HashCode.Combine(hash, key.GetHashCode())),
        keys => keys.ToList());
}
