using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfAiAccountingRepository
{
    public Task RecordProviderStartingAsync(long id, string token, AiAccountingReservationWrite reservation,
        CancellationToken cancellationToken) => WriteOwnedAsync(id, token, async (db, owned, ct) =>
    {
        var exchange = await db.AiConversationExchanges.SingleOrDefaultAsync(item => item.Id == owned.ExchangeId, ct)
            ?? throw new KeyNotFoundException("The conversation was removed before execution.");
        exchange.BillingReservationId = reservation.ReservationId;
        exchange.BillingMeterCode = reservation.MeterCode;
        exchange.BillingFeatureKey = reservation.FeatureKey;
        exchange.EstimatedQuantity = reservation.EstimatedQuantity;
        exchange.EstimatedInputTokens = reservation.EstimatedInputTokens;
        exchange.PricingPolicyVersion = reservation.PricingPolicyVersion;
        exchange.BillingEnabled = reservation.IsEnabled;
        owned.ReservationJson = reservation.Json;
        owned.Status = "provider_in_progress";
    }, false, cancellationToken);

    public Task RecordReleasePendingAsync(long id, string token, string reservationJson, CancellationToken cancellationToken) =>
        WriteOwnedAsync(id, token, (_, owned, _) =>
        {
            owned.ReservationJson = reservationJson;
            owned.Status = "release_pending";
            return Task.CompletedTask;
        }, false, cancellationToken);

    public Task CompleteCommitAsync(long id, string token, int? quantity, string usageEventId, CancellationToken cancellationToken) =>
        WriteOwnedAsync(id, token, async (db, owned, ct) =>
        {
            var exchange = await db.AiConversationExchanges.SingleOrDefaultAsync(item => item.Id == owned.ExchangeId, ct);
            if (exchange is not null)
            {
                var assistant = await db.AiConversationMessages.SingleOrDefaultAsync(item => item.Id == exchange.AssistantMessageId, ct);
                if (assistant is not null)
                {
                    assistant.ChargedCredits = quantity;
                    assistant.BillingUsageEventId = usageEventId;
                }
                exchange.Status = "completed";
                exchange.FailureCode = string.Empty;
            }
            owned.Status = "completed";
            owned.FailureCode = string.Empty;
            await CompleteDirectReceiptAsync(db, owned, "completed", ct);
        }, true, cancellationToken);

    public Task CompleteReleaseAsync(long id, string token, CancellationToken cancellationToken) =>
        CompleteInterruptedAsync(id, token, false, cancellationToken);

    public Task RejectReservationAsync(long id, string token, CancellationToken cancellationToken) =>
        CompleteInterruptedAsync(id, token, true, cancellationToken);

    private Task CompleteInterruptedAsync(long id, string token, bool rejected, CancellationToken cancellationToken) =>
        WriteOwnedAsync(id, token, async (db, owned, ct) =>
        {
            if (rejected && (owned.Status != "reservation_pending" || !string.IsNullOrEmpty(owned.ReservationJson)))
                throw new InvalidDataException("Only an unaccepted reservation can be rejected.");
            var code = rejected ? "ai_reservation_rejected" : "ai_execution_interrupted";
            var exchange = await db.AiConversationExchanges.SingleOrDefaultAsync(item => item.Id == owned.ExchangeId, ct);
            if (exchange is not null)
            {
                exchange.Status = rejected ? "failed" : "execution_unknown";
                exchange.FailureCode = code;
            }
            owned.Status = "released";
            owned.FailureCode = code;
            await CompleteDirectReceiptAsync(db, owned, rejected ? "rejected" : "execution_unknown", ct);
        }, true, cancellationToken);

    private static async Task CompleteDirectReceiptAsync(KanbanDbContext db, AiAccountingOperationEntity operation,
        string status, CancellationToken cancellationToken)
    {
        if (operation.DirectChatOperationId is not { } id) return;
        var receipt = await db.AiDirectChatOperations.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (receipt is null) return;
        receipt.Status = status;
        receipt.CompletedAt = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, cancellationToken));
        if (status == "completed") receipt.ResponseExpiresAt = receipt.CompletedAt.Value.AddHours(24);
    }

    public Task PersistReplyAsync(long id, string token, AiAccountingReplyWrite reply, CancellationToken cancellationToken) =>
        WriteOwnedAsync(id, token, async (db, operation, ct) =>
        {
            var conversation = await db.AiConversations.SingleOrDefaultAsync(item => item.Id == operation.ConversationId
                && item.WorkspaceId == reply.WorkspaceId && item.UserProfileId == reply.AccountId, ct)
                ?? throw new KeyNotFoundException("AI conversation was not found.");
            var exchange = await db.AiConversationExchanges.SingleAsync(item => item.Id == operation.ExchangeId, ct);
            var now = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, ct));
            if (conversation.Title == "New chat") conversation.Title = reply.Title;
            conversation.BoardId = reply.BoardId ?? conversation.BoardId;
            conversation.UpdatedAt = conversation.LastMessageAt = now;
            var user = new AiConversationMessageEntity
            {
                ConversationId = conversation.Id, Role = "user", Content = reply.Content,
                ClientMessageId = exchange.ClientMessageId, CreatedAt = now
            };
            var assistant = CreateAssistant(conversation.Id, now, reply);
            db.AiConversationMessages.AddRange(user, assistant);
            await db.SaveChangesAsync(ct);
            exchange.UserMessageId = user.Id;
            exchange.AssistantMessageId = assistant.Id;
            exchange.CalculatedQuantity = reply.CalculatedQuantity;
            exchange.PricingPolicyVersion = reply.PricingPolicyVersion;
            exchange.UsageFallbackApplied = reply.UsageFallbackApplied;
            exchange.Status = "commit_pending";
            exchange.UpdatedAt = now;
            operation.CommitRequestJson = reply.CommitRequestJson;
            operation.Status = "commit_pending";
        }, false, cancellationToken);

    private static AiConversationMessageEntity CreateAssistant(long conversationId, DateTimeOffset now, AiAccountingReplyWrite reply)
    {
        var source = reply.Assistant;
        var assistant = new AiConversationMessageEntity
        {
            ConversationId = conversationId, Role = "assistant", Content = source.Content, CreatedAt = now.AddMilliseconds(1),
            Provider = "openai", Model = source.Model, InputTokens = source.InputTokens,
            CachedInputTokens = source.CachedInputTokens, CacheWriteTokens = source.CacheWriteTokens,
            OutputTokens = source.OutputTokens, TotalTokens = source.TotalTokens,
            PricingPolicyVersion = reply.PricingPolicyVersion, EstimatedCredits = source.EstimatedCredits,
            BillingReservationId = source.BillingReservationId
        };
        foreach (var action in source.Actions)
            assistant.Actions.Add(new AiConversationActionEntity
            {
                Name = action.Name, Description = action.Description, ArgumentsJson = action.ArgumentsJson,
                IsAutoApplied = true, Status = "pending", CreatedAt = DateTimeOffset.UtcNow
            });
        return assistant;
    }
}
