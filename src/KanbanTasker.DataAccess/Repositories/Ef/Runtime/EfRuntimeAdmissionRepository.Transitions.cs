using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfRuntimeAdmissionRepository
{
    public async Task<RuntimeAdmissionSnapshot> InspectAsync(CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await RuntimeAdmissionLock.BeginAsync(db, cancellationToken);
        var authority = await ReadAuthorityAsync(db, cancellationToken);
        var now = await DatabaseClock.GetUtcNowAsync(db, cancellationToken);
        var count = await db.Set<RuntimeMembershipEntity>().CountAsync(row => row.LeaseExpiresAt > now, cancellationToken);
        var identity = authority.ConfigurationHash is null ? null : new RuntimeAdmissionIdentity(
            Enum.Parse<RuntimeAdmissionMode>(authority.Mode), authority.Deployment!, authority.ConfigurationHash);
        return new(authority.Epoch, identity, authority.Draining, count);
    }

    public async Task<RuntimeDrainPermit?> BeginDrainAsync(long expectedEpoch, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await RuntimeAdmissionLock.BeginAsync(db, cancellationToken);
        var authority = await ReadAuthorityAsync(db, cancellationToken);
        if (authority.Epoch != expectedEpoch) return null;
        authority.Draining = true;
        authority.DrainToken ??= Guid.NewGuid();
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(authority.Epoch, authority.DrainToken.Value);
    }

    public async Task<bool> TransitionAsync(RuntimeDrainPermit permit, RuntimeAdmissionIdentity target,
        bool oldProcessesVerifiedStopped, CancellationToken cancellationToken)
    {
        ValidateIdentity(target);
        if (!oldProcessesVerifiedStopped || permit.Token == Guid.Empty) return false;
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        RequireSupportedMode(db, target.Mode);
        await using var transaction = await RuntimeAdmissionLock.BeginAsync(db, cancellationToken);
        var authority = await ReadAuthorityAsync(db, cancellationToken);
        if (!authority.Draining || authority.Epoch != permit.Epoch || authority.DrainToken != permit.Token) return false;
        var now = await DatabaseClock.GetUtcNowAsync(db, cancellationToken);
        if (await db.Set<RuntimeMembershipEntity>().AnyAsync(row => row.LeaseExpiresAt > now, cancellationToken)) return false;
        var legacy = await db.Set<RuntimeOwnershipEntity>().SingleAsync(row => row.Name == "single", cancellationToken);
        if (legacy.OwnerToken != MultiFence && legacy.LeaseExpiresAt > now) return false;

        await PruneExpiredAsync(db, now, cancellationToken);
        authority.Epoch = checked(authority.Epoch + 1);
        authority.Mode = target.Mode.ToString();
        authority.Deployment = target.Deployment;
        authority.ConfigurationHash = target.ConfigurationHash;
        authority.Draining = false;
        authority.DrainToken = null;
        SetLegacyLease(legacy, target.Mode, Guid.Empty, Released);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
