using System.Text.RegularExpressions;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfRuntimeAdmissionRepository(
    IDbContextFactory<KanbanDbContext> factory,
    ILogger<EfRuntimeAdmissionRepository> logger) : IRuntimeAdmissionRepository
{
    public EfRuntimeAdmissionRepository(IDbContextFactory<KanbanDbContext> factory)
        : this(factory, NullLogger<EfRuntimeAdmissionRepository>.Instance)
    {
    }

    // Not a process token. Old Single acquire/renew/release operations cannot replace this fence.
    private static readonly Guid MultiFence = new("f67c79d5-0432-4a84-b02e-f1b1abc8ce1f");
    private static readonly DateTime FenceExpiry = new(9999, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Released = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public async Task<RuntimeMembership?> TryJoinAsync(RuntimeAdmissionIdentity identity, Guid processId,
        int leaseSeconds, CancellationToken cancellationToken)
    {
        ValidateIdentity(identity);
        ValidateLease(processId, leaseSeconds);
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        RequireSupportedMode(db, identity.Mode);
        await using var transaction = await RuntimeAdmissionLock.BeginAsync(db, cancellationToken, logger);
        var authority = await ReadAuthorityAsync(db, cancellationToken);
        var legacy = await db.Set<RuntimeOwnershipEntity>().SingleAsync(row => row.Name == "single", cancellationToken);
        var now = await DatabaseClock.GetUtcNowAsync(db, cancellationToken);
        if (!CanJoin(authority, legacy, identity, now)) return null;
        await PruneExpiredAsync(db, now, cancellationToken);
        var members = db.Set<RuntimeMembershipEntity>();
        var activeCount = await members.CountAsync(cancellationToken);
        if (activeCount >= (identity.Mode == RuntimeAdmissionMode.Single ? 1 : 1024)) return null;
        if (await members.AnyAsync(row => row.ProcessId == processId, cancellationToken)) return null;

        authority.Deployment ??= identity.Deployment;
        authority.ConfigurationHash ??= identity.ConfigurationHash;
        var expiry = now.AddSeconds(leaseSeconds);
        members.Add(new RuntimeMembershipEntity { ProcessId = processId, Epoch = authority.Epoch, LeaseExpiresAt = expiry });
        SetLegacyLease(legacy, identity.Mode, processId, expiry);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(processId, authority.Epoch, identity);
    }

    public async Task<bool> RenewAsync(RuntimeMembership membership, int leaseSeconds, CancellationToken cancellationToken)
    {
        ValidateIdentity(membership.Identity);
        ValidateLease(membership.ProcessId, leaseSeconds);
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await RuntimeAdmissionLock.BeginAsync(db, cancellationToken);
        var authority = await ReadAuthorityAsync(db, cancellationToken);
        if (authority.Draining || !Matches(authority, membership)) return false;
        var now = await DatabaseClock.GetUtcNowAsync(db, cancellationToken);
        var row = await db.Set<RuntimeMembershipEntity>().SingleOrDefaultAsync(
            value => value.ProcessId == membership.ProcessId && value.Epoch == membership.Epoch, cancellationToken);
        if (row is null || row.LeaseExpiresAt <= now) return false;
        var legacy = await db.Set<RuntimeOwnershipEntity>().SingleAsync(value => value.Name == "single", cancellationToken);
        if (!OwnsLegacy(legacy, membership, now)) return false;
        row.LeaseExpiresAt = now.AddSeconds(leaseSeconds);
        SetLegacyLease(legacy, membership.Identity.Mode, membership.ProcessId, row.LeaseExpiresAt);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task ReleaseAsync(RuntimeMembership membership, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await RuntimeAdmissionLock.BeginAsync(db, cancellationToken);
        var authority = await ReadAuthorityAsync(db, cancellationToken);
        if (!Matches(authority, membership)) return;
        await db.Set<RuntimeMembershipEntity>().Where(row => row.ProcessId == membership.ProcessId && row.Epoch == membership.Epoch)
            .ExecuteDeleteAsync(cancellationToken);
        if (membership.Identity.Mode == RuntimeAdmissionMode.Single)
            await db.Set<RuntimeOwnershipEntity>().Where(row => row.Name == "single" && row.OwnerToken == membership.ProcessId)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.OwnerToken, Guid.Empty)
                    .SetProperty(row => row.LeaseExpiresAt, Released), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static bool CanJoin(RuntimeTopologyEntity authority, RuntimeOwnershipEntity legacy,
        RuntimeAdmissionIdentity identity, DateTime now)
    {
        if (authority.Draining || authority.Mode != identity.Mode.ToString()) return false;
        if (authority.ConfigurationHash is not null && !MatchesIdentity(authority, identity)) return false;
        return identity.Mode == RuntimeAdmissionMode.Single
            ? legacy.LeaseExpiresAt <= now
            : legacy.OwnerToken == MultiFence && legacy.LeaseExpiresAt == FenceExpiry;
    }

    private static bool OwnsLegacy(RuntimeOwnershipEntity legacy, RuntimeMembership member, DateTime now) =>
        member.Identity.Mode == RuntimeAdmissionMode.Single
            ? legacy.OwnerToken == member.ProcessId && legacy.LeaseExpiresAt > now
            : legacy.OwnerToken == MultiFence && legacy.LeaseExpiresAt == FenceExpiry;

    private static void SetLegacyLease(RuntimeOwnershipEntity legacy, RuntimeAdmissionMode mode, Guid processId, DateTime expiry)
    {
        legacy.OwnerToken = mode == RuntimeAdmissionMode.Multi ? MultiFence : processId;
        legacy.LeaseExpiresAt = mode == RuntimeAdmissionMode.Multi ? FenceExpiry : expiry;
    }

    private static bool Matches(RuntimeTopologyEntity row, RuntimeMembership member) =>
        row.Epoch == member.Epoch && MatchesIdentity(row, member.Identity);

    private static bool MatchesIdentity(RuntimeTopologyEntity row, RuntimeAdmissionIdentity identity) =>
        row.Mode == identity.Mode.ToString() && row.Deployment == identity.Deployment && row.ConfigurationHash == identity.ConfigurationHash;

    private static Task<RuntimeTopologyEntity> ReadAuthorityAsync(KanbanDbContext db, CancellationToken token) =>
        db.Set<RuntimeTopologyEntity>().SingleAsync(row => row.Name == "kanban", token);

    private static Task<int> PruneExpiredAsync(KanbanDbContext db, DateTime now, CancellationToken token) =>
        db.Set<RuntimeMembershipEntity>().Where(row => row.LeaseExpiresAt <= now).ExecuteDeleteAsync(token);

    private static void RequireSupportedMode(KanbanDbContext db, RuntimeAdmissionMode mode)
    {
        if (mode == RuntimeAdmissionMode.Multi && db.Database.IsSqlite())
            throw new InvalidOperationException("SQLite supports only Single runtime admission.");
    }

    private static void ValidateIdentity(RuntimeAdmissionIdentity identity)
    {
        if (!Enum.IsDefined(identity.Mode) || !Regex.IsMatch(identity.Deployment, "^[A-Za-z0-9_-]{1,64}$", RegexOptions.None, TimeSpan.FromSeconds(1))
            || !Regex.IsMatch(identity.ConfigurationHash, "^[a-f0-9]{64}$", RegexOptions.None, TimeSpan.FromSeconds(1)))
            throw new ArgumentException("Runtime admission requires a bounded nonsecret deployment and configuration identity.");
    }

    private static void ValidateLease(Guid processId, int leaseSeconds)
    {
        if (processId == Guid.Empty || processId == MultiFence || leaseSeconds is < 1 or > 300)
            throw new ArgumentException("Runtime membership requires a fresh process identity and bounded lease.");
    }
}
