using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Api.MicrosoftTodo;

public sealed partial class MicrosoftTodoConnectionService
{
    private static async Task ConsumeConnectStateAsync(KanbanDbContext db, AuthStateEntity state,
        string stateHash, CancellationToken cancellationToken)
    {
        var accountId = state.UserProfileId!.Value;
        await using var transaction = await ProfileMutationLock.BeginAsync(db, accountId, cancellationToken);
        await ProfileMutationLock.RequireActiveActorAsync(db, accountId, cancellationToken);
        var claimed = await db.AuthStates.Where(row => row.Id == state.Id && row.ConsumedAt == null
                && row.StateHash == stateHash && row.ExpiresAt == state.ExpiresAt)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.ConsumedAt, DateTimeOffset.UtcNow), cancellationToken);
        if (claimed != 1 || state.ExpiresAt <= DateTimeOffset.UtcNow)
            throw new UnauthorizedAccessException("Microsoft To Do authorization state expired.");
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task<bool> CompleteRefreshAsync(KanbanDbContext db, MicrosoftTodoConnectionEntity connection,
        MicrosoftTodoRefreshClaim claim, TokenResponse refreshed, CancellationToken cancellationToken)
    {
        await using var transaction = await ProfileMutationLock.BeginAsync(db, connection.UserProfileId, cancellationToken);
        await ProfileMutationLock.RequireActiveActorAsync(db, connection.UserProfileId, cancellationToken);
        var completed = await MicrosoftTodoRefreshOwnership.CompleteAsync(db, claim,
            _tokenProtector.Protect(refreshed.AccessToken),
            string.IsNullOrWhiteSpace(refreshed.RefreshToken)
                ? connection.ProtectedRefreshToken : _tokenProtector.Protect(refreshed.RefreshToken),
            DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, refreshed.ExpiresIn)), DateTimeOffset.UtcNow, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return completed;
    }

    private static async Task<bool> RevokeRefreshAsync(KanbanDbContext db, int accountId,
        MicrosoftTodoRefreshClaim claim, CancellationToken cancellationToken)
    {
        await using var transaction = await ProfileMutationLock.BeginAsync(db, accountId, cancellationToken);
        await ProfileMutationLock.RequireActiveActorAsync(db, accountId, cancellationToken);
        var revoked = await MicrosoftTodoRefreshOwnership.RevokeAsync(db, claim, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return revoked;
    }
}
