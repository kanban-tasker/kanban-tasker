using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfAiDirectChatRepository(IDbContextFactory<KanbanDbContext> factory) : IAiDirectChatRepository
{
    public async Task<DirectChatReceipt?> FindAsync(int accountId, int workspaceId, string identityHash, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var row = await db.AiDirectChatOperations.AsNoTracking().SingleOrDefaultAsync(item =>
            item.UserProfileId == accountId && item.WorkspaceId == workspaceId && item.IdentityHash == identityHash, cancellationToken);
        if (row is null) return null;
        var accounting = await db.AiAccountingOperations.AsNoTracking()
            .Where(item => item.DirectChatOperationId == row.Id).Select(item => new { item.Id, item.Status, item.FailureCode }).SingleOrDefaultAsync(cancellationToken);
        var now = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, cancellationToken));
        return new(row.Id, accounting?.Id ?? 0, row.RequestHash, accounting?.Status ?? row.Status,
            row.ProtectedResponse, row.ResponseExpiresAt is { } expiry && expiry <= now, accounting?.FailureCode ?? string.Empty);
    }

    public async Task<DirectChatAcceptance> AcceptAsync(DirectChatAcceptanceRequest request, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        try
        {
            await using var transaction = await ProfileMutationLock.BeginAsync(db, request.AccountId, cancellationToken);
            await ProfileMutationLock.RequireActiveActorAsync(db, request.AccountId, cancellationToken);
            if (!await db.WorkspaceMembers.AnyAsync(member => member.UserProfileId == request.AccountId
                    && member.WorkspaceId == request.WorkspaceId && member.Workspace != null
                    && member.Workspace.ArchivedAt == null && member.Workspace.DeletionToken == null, cancellationToken))
                throw new UnauthorizedAccessException("The AI workspace is no longer available.");
            if (request.BoardId is { } boardId && !await db.Boards.AnyAsync(board => board.Id == boardId
                    && board.WorkspaceId == request.WorkspaceId && board.ArchivedAt == null, cancellationToken))
                throw new UnauthorizedAccessException("The AI board is no longer available.");
            var now = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, cancellationToken));
            var receipt = new AiDirectChatOperationEntity
            {
                UserProfileId = request.AccountId, WorkspaceId = request.WorkspaceId,
                IdentityHash = request.IdentityHash, RequestHash = request.RequestHash, CreatedAt = now
            };
            db.AiDirectChatOperations.Add(receipt);
            await db.SaveChangesAsync(cancellationToken);
            var accounting = new AiAccountingOperationEntity
            {
                DirectChatOperationId = receipt.Id, UserProfileId = request.AccountId, WorkspaceId = request.WorkspaceId,
                AttemptToken = request.AttemptToken, RecoveryAttempts = 1, ReservationRequestJson = request.ReservationRequestJson,
                CreatedAt = now, UpdatedAt = now, LockedUntil = now.AddSeconds(AiAccountingOwnership.LeaseSeconds)
            };
            db.AiAccountingOperations.Add(accounting);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new(new(receipt.Id, accounting.Id, receipt.RequestHash, accounting.Status, string.Empty, false), true);
        }
        catch (DbUpdateException)
        {
            var winner = await FindAsync(request.AccountId, request.WorkspaceId, request.IdentityHash, cancellationToken);
            if (winner is null) throw;
            return new(winner, false);
        }
    }

    public Task ProviderStartingAsync(long operationId, string token, string reservationJson, CancellationToken cancellationToken) =>
        WriteOwnedAsync(operationId, token, (_, operation, _, _) =>
        {
            operation.ReservationJson = reservationJson;
            operation.Status = "provider_in_progress";
        }, cancellationToken);

    public Task PersistResponseAsync(long operationId, string token, string protectedResponse, string commitJson,
        TimeSpan responseRetention, CancellationToken cancellationToken) =>
        WriteOwnedAsync(operationId, token, (receipt, operation, now, _) =>
        {
            receipt.ProtectedResponse = protectedResponse;
            receipt.ResponseExpiresAt = now.Add(responseRetention);
            operation.CommitRequestJson = commitJson;
            operation.Status = "commit_pending";
        }, cancellationToken);

    private async Task WriteOwnedAsync(long id, string token,
        Action<AiDirectChatOperationEntity, AiAccountingOperationEntity, DateTimeOffset, CancellationToken> mutation,
        CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(5);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await AiAccountingOwnership.LockAsync(db, id, token, cancellationToken) != 1)
            throw new OperationCanceledException("The AI accounting attempt no longer owns its receipt.");
        var operation = await db.AiAccountingOperations.SingleAsync(item => item.Id == id, cancellationToken);
        var receipt = await db.AiDirectChatOperations.SingleAsync(item => item.Id == operation.DirectChatOperationId, cancellationToken);
        if (!await db.WorkspaceMembers.AnyAsync(member => member.UserProfileId == receipt.UserProfileId
                && member.WorkspaceId == receipt.WorkspaceId && member.Workspace != null
                && member.Workspace.ArchivedAt == null && member.Workspace.DeletionToken == null, cancellationToken))
            throw new UnauthorizedAccessException("The AI workspace is no longer available.");
        var now = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, cancellationToken));
        mutation(receipt, operation, now, cancellationToken);
        operation.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        if (await AiAccountingOwnership.LockAsync(db, id, token, cancellationToken) != 1)
            throw new OperationCanceledException("The AI accounting attempt expired before persistence.");
        await transaction.CommitAsync(cancellationToken);
    }
}
