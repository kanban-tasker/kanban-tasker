using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace KanbanTasker.DataAccess.Queries;

/// <summary>Serializes account-scoped quota checks with their writes across API instances.</summary>
public static class ProfileMutationLock
{
    public static async Task RequireActiveActorAsync(KanbanDbContext db, int actorProfileId, CancellationToken cancellationToken)
    {
        if (!await IsActorActiveAsync(db, actorProfileId, cancellationToken))
            throw new Repositories.Contracts.AccountDeletionAdmissionException();
    }

    /// <summary>Call only after acquiring the actor's profile lock; shared members are not actors.</summary>
    public static Task<bool> IsActorActiveAsync(KanbanDbContext db, int actorProfileId, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Actor admission requires a profile-locked transaction.");
        return db.UserProfiles.AsNoTracking().AnyAsync(profile =>
            profile.Id == actorProfileId && profile.DeletionRequestedAt == null, cancellationToken);
    }

    public static Task<int[]> GetWorkspaceProfileIdsAsync(KanbanDbContext db, int workspaceId, CancellationToken cancellationToken) =>
        db.WorkspaceMembers.AsNoTracking().Where(member => member.WorkspaceId == workspaceId)
            .Select(member => member.UserProfileId).Distinct().OrderBy(id => id).ToArrayAsync(cancellationToken);

    public static async Task<IDbContextTransaction> BeginAsync(KanbanDbContext db, IReadOnlyList<int> profileIds, CancellationToken cancellationToken)
    {
        var ordered = profileIds.Distinct().Order().ToArray();
        if (ordered.Length == 0) throw new UnauthorizedAccessException("Workspace access is no longer available.");
        var transaction = await BeginAsync(db, ordered[0], cancellationToken);
        try
        {
            foreach (var profileId in ordered.Skip(1))
                if (!await AcquireAsync(db, profileId, cancellationToken))
                    throw new UnauthorizedAccessException("Workspace access changed during the operation.");
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    public static async Task<IDbContextTransaction> BeginAsync(KanbanDbContext db, int userProfileId, CancellationToken cancellationToken)
    {
        var isolation = db.Database.IsSqlite() ? IsolationLevel.Serializable : IsolationLevel.ReadCommitted;
        var transaction = await db.Database.BeginTransactionAsync(isolation, cancellationToken);
        try
        {
            if (!await AcquireAsync(db, userProfileId, cancellationToken))
                throw new UnauthorizedAccessException("The authenticated Kanban user profile no longer exists.");
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    public static async Task<bool> AcquireAsync(KanbanDbContext db, int userProfileId, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A profile mutation lock requires an active transaction.");

        using var activity = Diagnostics.PersistenceTelemetry.Source.StartActivity("db.profile-lock.acquire");
        var provider = db.Database.ProviderName ?? string.Empty;
        var query = provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase)
            ? """SELECT 1 FROM "UserProfiles" WHERE "Id" = @userProfileId FOR UPDATE"""
            : provider.Contains("SqlServer", StringComparison.OrdinalIgnoreCase)
                ? "SELECT 1 FROM [UserProfiles] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = @userProfileId"
                : null;
        if (query is null)
            return await db.UserProfiles.Where(user => user.Id == userProfileId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(user => user.LastSeenAt, user => user.LastSeenAt), cancellationToken) == 1;

        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = query;
        command.Transaction = db.Database.CurrentTransaction.GetDbTransaction();
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@userProfileId";
        parameter.DbType = DbType.Int32;
        parameter.Value = userProfileId;
        command.Parameters.Add(parameter);
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }
}
