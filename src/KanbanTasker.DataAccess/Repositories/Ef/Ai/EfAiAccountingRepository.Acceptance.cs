using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfAiAccountingRepository
{
    public async Task<AiAccountingAccepted> AcceptAsync(AiAccountingAcceptance acceptance, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        try
        {
            return await InsertAcceptanceAsync(db, acceptance, cancellationToken);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            var winner = await db.AiConversationExchanges.AsNoTracking().SingleOrDefaultAsync(item =>
                item.ConversationId == acceptance.ConversationId && item.ClientMessageId == acceptance.ClientMessageId,
                cancellationToken);
            if (winner is null) throw;
            return new AiAccountingAccepted(winner.Id, null, false);
        }
    }

    private static async Task<AiAccountingAccepted> InsertAcceptanceAsync(KanbanDbContext db,
        AiAccountingAcceptance acceptance, CancellationToken cancellationToken)
    {
        await using var transaction = await ProfileMutationLock.BeginAsync(db, acceptance.AccountId, cancellationToken);
        await ProfileMutationLock.RequireActiveActorAsync(db, acceptance.AccountId, cancellationToken);
        var now = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, cancellationToken));
        var exchange = new AiConversationExchangeEntity
        {
            ConversationId = acceptance.ConversationId,
            ClientMessageId = acceptance.ClientMessageId,
            RequestHash = acceptance.RequestHash,
            BoardId = acceptance.BoardId,
            Status = "processing",
            Attempt = 1,
            CreatedAt = now,
            UpdatedAt = now
        };
        var operation = new AiAccountingOperationEntity
        {
            ConversationId = acceptance.ConversationId,
            UserProfileId = acceptance.AccountId,
            WorkspaceId = acceptance.WorkspaceId,
            AttemptToken = acceptance.AttemptToken,
            RecoveryAttempts = 1,
            ReservationRequestJson = acceptance.ReservationRequestJson,
            CreatedAt = now,
            UpdatedAt = now,
            LockedUntil = now.AddSeconds(AiAccountingOwnership.LeaseSeconds)
        };
        db.AiConversationExchanges.Add(exchange);
        await db.SaveChangesAsync(cancellationToken);
        operation.ExchangeId = exchange.Id;
        db.AiAccountingOperations.Add(operation);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new AiAccountingAccepted(exchange.Id, operation.Id, true);
    }
}
