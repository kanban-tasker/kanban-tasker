using System.Runtime.CompilerServices;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfAccountDeletionOperationRepository
{
    public async Task<bool> ResumeAppleAsync(long id, int accountId, AccountDeletionGrantClaim? grant,
        string protectedPayload, CancellationToken cancellationToken,
        IReadOnlyList<AccountDeletionAppleIdentity>? expectedAppleIdentities = null)
    {
        if (id < 1 || accountId < 1 || string.IsNullOrWhiteSpace(protectedPayload) || protectedPayload.Length > 128_000)
            throw new ArgumentException("A valid account and bounded encrypted recovery payload are required.");

        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, accountId, cancellationToken);
        var now = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, cancellationToken));
        var operation = await db.AccountDeletionOperations.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == id && item.UserProfileId == accountId, cancellationToken);
        if (operation is null || operation.WorkflowVersion != 1 || operation.Status != "attention"
            || operation.Stage != "apple_exchange_uncertain"
            || operation.FailureCode != "account_deletion_apple_reauthorization_required"
            || operation.PayloadExpiresAt <= now)
            return false;

        if (grant is null && expectedAppleIdentities is not { Count: > 0 })
            throw new UnauthorizedAccessException("Native Apple recovery requires a linked identity.");
        if (expectedAppleIdentities is not null)
        {
            var linked = await db.UserIdentities.AsNoTracking()
                .Where(identity => identity.UserProfileId == accountId && identity.Provider == "apple")
                .Select(identity => new AccountDeletionAppleIdentity(identity.Issuer, identity.Subject))
                .ToListAsync(cancellationToken);
            if (!linked.ToHashSet().SetEquals(expectedAppleIdentities))
                throw new UnauthorizedAccessException("Linked Apple identities changed.");
        }

        // Grant consumption and resume either both commit or both roll back. Native codes
        // are verified at the durable exchange stage before any external deletion effect.
        // Neither path extends the original seven-day window.
        if (grant is not null) await ConsumeGrantAsync(db, accountId, grant, now, cancellationToken);
        var databaseNow = db.Database.IsNpgsql() ? "clock_timestamp()"
            : db.Database.IsSqlite() ? "strftime('%Y-%m-%d %H:%M:%f+00:00', 'now')" : "SYSUTCDATETIME()";
        var unexpired = db.Database.IsSqlite()
            ? "julianday(\"PayloadExpiresAt\") > julianday('now')" : "\"PayloadExpiresAt\" > " + databaseNow;
        var sql = "UPDATE \"AccountDeletionOperations\" SET \"Status\" = 'pending', \"Stage\" = 'apple_exchange_pending', "
            + "\"ProtectedPayload\" = {2}, \"FailureCode\" = '', \"AttemptToken\" = '', \"LockedUntil\" = NULL, "
            + "\"UpdatedAt\" = " + databaseNow + ", \"NextAttemptAt\" = " + databaseNow
            + " WHERE \"Id\" = {0} AND \"UserProfileId\" = {1} AND \"WorkflowVersion\" = 1 "
            + "AND \"Status\" = 'attention' AND \"Stage\" = 'apple_exchange_uncertain' "
            + "AND \"FailureCode\" = 'account_deletion_apple_reauthorization_required' AND " + unexpired;
        var changed = await db.Database.ExecuteSqlInterpolatedAsync(
            FormattableStringFactory.Create(sql, id, accountId, protectedPayload), cancellationToken);
        if (changed != 1) return false;
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
