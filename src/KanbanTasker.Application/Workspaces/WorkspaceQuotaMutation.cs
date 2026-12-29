using KanbanTasker.DataAccess;
using KanbanTasker.Application.Account;
using KanbanTasker.DataAccess.Queries;
using Microsoft.EntityFrameworkCore.Storage;

namespace KanbanTasker.Application.Workspaces;

/// <summary>Shared content counts against every member's account, not just the acting account.</summary>
internal sealed class WorkspaceQuotaMutation(IDbContextTransaction transaction, IReadOnlyList<int> profileIds) : IAsyncDisposable
{
    public IReadOnlyList<int> ProfileIds { get; } = profileIds;

    public static async Task<WorkspaceQuotaMutation> BeginAsync(KanbanDbContext db, WorkspaceSession session, CancellationToken cancellationToken)
    {
        var members = await ProfileMutationLock.GetWorkspaceProfileIdsAsync(db, session.WorkspaceId, cancellationToken);
        if (!members.Contains(session.UserProfileId))
            throw new WorkspaceException(WorkspaceException.NotFound, "Workspace access is no longer available.");
        var transaction = await ProfileMutationLock.BeginAsync(db, members, cancellationToken);
        try
        {
            await AccountDeletionMutationAdmission.RequireActiveActorAsync(db, session.UserProfileId, cancellationToken);
            var current = await ProfileMutationLock.GetWorkspaceProfileIdsAsync(db, session.WorkspaceId, cancellationToken);
            if (!members.SequenceEqual(current))
                throw new WorkspaceException(WorkspaceException.RestoreStateChanged, "Workspace membership changed. Retry the operation.");
            return new(transaction, members);
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    public Task CommitAsync(CancellationToken cancellationToken) => transaction.CommitAsync(cancellationToken);
    public ValueTask DisposeAsync() => transaction.DisposeAsync();
}
