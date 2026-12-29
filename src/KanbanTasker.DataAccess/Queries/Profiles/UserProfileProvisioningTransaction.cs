using KanbanTasker.DataAccess.Entities;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace KanbanTasker.DataAccess.Queries;

/// <summary>
/// Owns first-profile insertion or an existing profile mutation lock. The caller
/// stages its default workspace and welcome outbox entry before committing.
/// </summary>
public sealed class UserProfileProvisioningTransaction : IAsyncDisposable
{
    private readonly IDbContextTransaction _transaction;

    private UserProfileProvisioningTransaction(UserProfileEntity user, bool created, IDbContextTransaction transaction)
    {
        User = user;
        Created = created;
        _transaction = transaction;
    }

    public UserProfileEntity User { get; }

    public bool Created { get; }

    public Task CommitAsync(CancellationToken cancellationToken) => _transaction.CommitAsync(cancellationToken);

    public ValueTask DisposeAsync() => _transaction.DisposeAsync();

    public static async Task<UserProfileProvisioningTransaction?> BeginAsync(
        KanbanDbContext db,
        int? existingProfileId,
        UserProfileEntity candidate,
        CancellationToken cancellationToken)
    {
        var existing = existingProfileId is { } profileId
            ? await db.UserProfiles.SingleOrDefaultAsync(user => user.Id == profileId, cancellationToken)
            : await FindByIdentityAsync(db, candidate, cancellationToken);

        if (existing is not null)
        {
            return await LockExistingAsync(db, existing, cancellationToken);
        }

        // A missing internally authenticated profile must never be recreated from
        // the token's display claims. Only legacy external identities may provision.
        if (existingProfileId.HasValue)
        {
            return null;
        }

        var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            db.UserProfiles.Add(candidate);
            await db.SaveChangesAsync(cancellationToken);
            return new UserProfileProvisioningTransaction(candidate, true, transaction);
        }
        catch (DbUpdateException exception) when (IsIdentityConflict(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            await transaction.DisposeAsync();
            db.ChangeTracker.Clear();
            var winner = await FindByIdentityAsync(db, candidate, cancellationToken)
                ?? throw new InvalidOperationException("The concurrently provisioned profile no longer exists.");
            return await LockExistingAsync(db, winner, cancellationToken);
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    private static async Task<UserProfileProvisioningTransaction> LockExistingAsync(
        KanbanDbContext db,
        UserProfileEntity user,
        CancellationToken cancellationToken)
    {
        var transaction = await ProfileMutationLock.BeginAsync(db, user.Id, cancellationToken);
        try
        {
            await db.Entry(user).ReloadAsync(cancellationToken);
            await ProfileMutationLock.RequireActiveActorAsync(db, user.Id, cancellationToken);
            return new(user, false, transaction);
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    private static Task<UserProfileEntity?> FindByIdentityAsync(
        KanbanDbContext db,
        UserProfileEntity candidate,
        CancellationToken cancellationToken) =>
        db.UserProfiles.SingleOrDefaultAsync(user =>
            user.Provider == candidate.Provider && user.SubjectId == candidate.SubjectId, cancellationToken);

    private static bool IsIdentityConflict(DbUpdateException exception) => exception.InnerException switch
    {
        PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_UserProfiles_Provider_SubjectId" } => true,
        SqlException { Number: 2601 or 2627 } sql =>
            sql.Message.Contains("IX_UserProfiles_Provider_SubjectId", StringComparison.Ordinal),
        SqliteException { SqliteExtendedErrorCode: 2067 } sqlite =>
            sqlite.Message.Contains("UserProfiles.Provider, UserProfiles.SubjectId", StringComparison.Ordinal),
        _ => false
    };
}
