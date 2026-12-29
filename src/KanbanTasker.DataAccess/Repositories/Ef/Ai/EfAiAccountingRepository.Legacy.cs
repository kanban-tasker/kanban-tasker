using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfAiAccountingRepository
{
    public async Task<IReadOnlyList<AiLegacyAccountingCandidate>> FindLegacyDueAsync(CancellationToken cancellationToken)
    {
        await using var db = await OpenAsync(cancellationToken);
        var old = db.Database.IsSqlite()
            ? db.AiConversationExchanges.FromSqlRaw("""
                SELECT * FROM "AiConversationExchanges"
                WHERE "Status" IN ('processing', 'response_persisted', 'commit_pending', 'release_pending')
                    AND julianday("UpdatedAt") <= julianday('now', '-5 minutes')
                """)
            : db.AiConversationExchanges.Where(item => (item.Status == "processing" || item.Status == "response_persisted"
                    || item.Status == "commit_pending" || item.Status == "release_pending")
                && item.UpdatedAt <= DateTimeOffset.UtcNow.AddMinutes(-5));
        var candidates = await old.AsNoTracking()
            .Where(item => !db.AiAccountingOperations.Any(operation => operation.ExchangeId == item.Id)
                && item.Conversation != null && item.Conversation.UserProfileId != null)
            .OrderBy(item => item.Id)
            .Select(item => new { Exchange = item, WorkspaceId = item.Conversation!.WorkspaceId,
                UserProfileId = item.Conversation.UserProfileId!.Value })
            .Take(25).ToListAsync(cancellationToken);
        var result = new List<AiLegacyAccountingCandidate>();
        foreach (var candidate in candidates)
            result.Add(await LegacySnapshotAsync(db, candidate.Exchange, candidate.UserProfileId, candidate.WorkspaceId, cancellationToken));
        return result;
    }

    public async Task<AiLegacyAccountingCandidate> ReadLegacyAsync(long exchangeId, int accountId, int workspaceId,
        CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var exchange = await db.AiConversationExchanges.AsNoTracking().SingleAsync(item => item.Id == exchangeId
            && item.Conversation != null && item.Conversation.UserProfileId == accountId
            && item.Conversation.WorkspaceId == workspaceId, cancellationToken);
        return await LegacySnapshotAsync(db, exchange, accountId, workspaceId, cancellationToken);
    }

    public async Task<AiAccountingSnapshot> AdoptLegacyAsync(AiLegacyAccountingAdoption adoption, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var now = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, cancellationToken));
        var operation = new AiAccountingOperationEntity
        {
            ExchangeId = adoption.ExchangeId, ConversationId = adoption.ConversationId,
            UserProfileId = adoption.AccountId, WorkspaceId = adoption.WorkspaceId, CreatedAt = now, UpdatedAt = now,
            Status = adoption.Status, FailureCode = adoption.FailureCode,
            ReservationJson = adoption.ReservationJson, CommitRequestJson = adoption.CommitRequestJson
        };
        db.AiAccountingOperations.Add(operation);
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            var winner = await db.AiAccountingOperations.AsNoTracking()
                .SingleOrDefaultAsync(item => item.ExchangeId == adoption.ExchangeId, cancellationToken);
            if (winner is null) throw;
            return Snapshot(winner);
        }
        return Snapshot(operation);
    }

    private static async Task<AiLegacyAccountingCandidate> LegacySnapshotAsync(KanbanDbContext db,
        AiConversationExchangeEntity exchange, int accountId, int workspaceId, CancellationToken cancellationToken)
    {
        AiAccountingAssistant? reply = null;
        if (!string.IsNullOrWhiteSpace(exchange.BillingReservationId)
            && exchange.Status is "response_persisted" or "commit_pending")
        {
            var assistant = await db.AiConversationMessages.AsNoTracking().Include(message => message.Actions)
                .SingleOrDefaultAsync(message => message.Id == exchange.AssistantMessageId
                    && message.ConversationId == exchange.ConversationId && message.Role == "assistant", cancellationToken);
            if (assistant is not null)
                reply = new AiAccountingAssistant(assistant.Content, assistant.Model,
                    assistant.InputTokens, assistant.CachedInputTokens, assistant.CacheWriteTokens, assistant.OutputTokens,
                    assistant.TotalTokens, assistant.EstimatedCredits, assistant.BillingReservationId,
                    assistant.Actions.Select(action => new AiAccountingAction(action.Name, action.Description,
                        action.ArgumentsJson)).ToList());
        }
        return new(exchange.Id, exchange.ConversationId, accountId, workspaceId, exchange.Status,
            new(string.Empty, exchange.BillingReservationId, exchange.BillingMeterCode, exchange.BillingFeatureKey,
                exchange.EstimatedQuantity, exchange.EstimatedInputTokens, exchange.PricingPolicyVersion, exchange.BillingEnabled),
            exchange.CalculatedQuantity, exchange.PricingPolicyVersion, exchange.UsageFallbackApplied, reply);
    }
}
