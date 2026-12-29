using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Queries;

namespace KanbanTasker.Application.Account;

/// <summary>Rejects new actor-owned work without blocking healthy members of shared workspaces.</summary>
public static class AccountDeletionMutationAdmission
{
    public static async Task RequireActiveActorAsync(KanbanDbContext db, int actorProfileId, CancellationToken cancellationToken)
    {
        if (!await ProfileMutationLock.IsActorActiveAsync(db, actorProfileId, cancellationToken))
            throw new AccountDeletionPendingException();
    }
}
