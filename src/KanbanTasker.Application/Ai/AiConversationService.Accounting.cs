using KanbanTasker.AI.Abstractions;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Application.Ai;

public sealed partial class AiConversationService
{
    private async Task<SendAiConversationMessageResponseDto> SendDurableAsync(
        WorkspaceSession session, long conversationId, SendAiConversationMessageRequestDto request,
        bool includeHistory, CancellationToken cancellationToken)
    {
        var content = NormalizeMessageContent(request.Content);
        var identity = NormalizeClientMessageId(request.ClientMessageId);
        var hash = CreateRequestHash(content, request.BoardId, request.ContextMessages);
        var legacyHash = CreateLegacyRequestHash(content, request.BoardId, request.ContextMessages);
        await EnsureAiAssistantEntitledAsync(session, cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var conversation = await GetConversationEntityAsync(db, session, conversationId, cancellationToken);
        await EnsureBoardInWorkspaceAsync(db, session.WorkspaceId, request.BoardId, cancellationToken);
        var existing = await db.AiConversationExchanges.AsNoTracking().SingleOrDefaultAsync(item =>
            item.ConversationId == conversationId && item.ClientMessageId == identity, cancellationToken);
        if (existing is not null)
            return await ResumeExchangeAsync(session, existing, hash, legacyHash, request.BoardId, includeHistory, cancellationToken);

        regionalPolicy.EnsureNewWorkAllowed();

        var history = await LoadHistoryMessagesAsync(db, conversationId, cancellationToken);
        var context = request.ContextMessages.Where(message => !string.IsNullOrWhiteSpace(message.Role)
                && !string.IsNullOrWhiteSpace(message.Content))
            .Select(message => new AiChatMessage(message.Role, message.Content));
        var aiRequest = new AiChatRequest(context.Concat(history).Append(new(UserRole, content)).ToList(),
            session.WorkspaceId.ToString(), (request.BoardId ?? conversation.BoardId)?.ToString());
        var prepared = billingUsageGate.PrepareReservation(session.UserProfileId.ToString(), aiRequest,
            CreateBillingIdempotencyKey(session.UserProfileId, conversationId, identity, 1));
        var token = "v1:" + Guid.NewGuid().ToString("N");
        var accepted = await accounting.AcceptAsync(new AiAccountingAcceptance(
            session.UserProfileId, session.WorkspaceId, conversationId, identity, hash, request.BoardId, token,
            AiAccountingRecoveryProcessor.Write(prepared, 16000)), cancellationToken);
        if (!accepted.Created)
        {
            db.ChangeTracker.Clear();
            existing = await db.AiConversationExchanges.AsNoTracking().SingleAsync(item =>
                item.Id == accepted.ExchangeId && item.ConversationId == conversationId, cancellationToken);
            return await ResumeExchangeAsync(session, existing, hash, legacyHash, request.BoardId, includeHistory, cancellationToken);
        }
        var operationId = accepted.OperationId ?? throw new InvalidDataException("The accepted exchange has no accounting operation.");
        await using var lease = new AiAccountingLease(accounting, operationId, token, cancellationToken);
        var recovery = new AiAccountingRecoveryProcessor(accounting, billingUsageGate);
        var reservationEstablished = false;
        try
        {
            var reservation = await billingUsageGate.ReservePreparedAsync(prepared, lease.Token);
            reservationEstablished = true;
            await RecordProviderStartAsync(operationId, token, reservation, lease.Token);
            var response = await aiAssistantService.ChatAsync(aiRequest, lease.Token);
            await PersistReplyAsync(operationId, token, session, content, request.BoardId, reservation, response, lease.Token);
            await recovery.ReconcileOwnedAsync(operationId, token, lease.Token);
        }
        catch (Exception exception)
        {
            // Independent bounded cleanup survives request cancellation. A lost claim cannot mutate anything.
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                if (!reservationEstablished && exception is IBillingReservationFailure { ReservationDefinitelyRejected: true })
                    await recovery.RejectReservationOwnedAsync(operationId, token, cleanup.Token);
                else
                    await recovery.ReconcileOwnedAsync(operationId, token, cleanup.Token);
            }
            catch
            {
                await recovery.DeferOwnedAsync(operationId, token);
            }
            throw;
        }
        return await ReadCompletedAsync(session, accepted.ExchangeId, includeHistory, cancellationToken);
    }

    private Task RecordProviderStartAsync(long operationId, string token, BillingUsageReservation reservation,
        CancellationToken cancellationToken) =>
        accounting.RecordProviderStartingAsync(operationId, token, new AiAccountingReservationWrite(
            AiAccountingRecoveryProcessor.Write(reservation, 4000), reservation.ReservationId, reservation.MeterCode,
            reservation.FeatureKey, reservation.EstimatedQuantity, reservation.EstimatedInputTokens,
            reservation.PricingPolicyVersion, reservation.IsEnabled), cancellationToken);

    private async Task<SendAiConversationMessageResponseDto> ResumeExchangeAsync(WorkspaceSession session,
        AiConversationExchangeEntity exchange, string hash, string legacyHash, int? boardId, bool includeHistory,
        CancellationToken cancellationToken)
    {
        var expectedHash = exchange.RequestHash.StartsWith("v2:", StringComparison.Ordinal) ? hash : legacyHash;
        if (string.IsNullOrEmpty(expectedHash) || exchange.RequestHash != expectedHash || exchange.BoardId != boardId)
            throw new AiConversationConflictException("ai_request_conflict", "This message identifier was used for different content.");
        if (exchange.Status == ExchangeCompletedStatus)
            return await ReadCompletedAsync(session, exchange.Id, includeHistory, cancellationToken);
        if (exchange.Status == ExchangeFailedStatus && exchange.FailureCode == "ai_reservation_rejected")
            throw new AiConversationConflictException("ai_request_rejected", "The credit reservation was rejected before AI execution.");
        if (exchange.Status is "execution_unknown" or ExchangeFailedStatus)
            throw new AiConversationConflictException("ai_execution_unknown",
                "Execution was interrupted. Verify the workspace before sending a new request.");
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var operation = await accounting.FindForExchangeAsync(exchange.Id, cancellationToken);
        operation ??= await new AiLegacyAccountingRecovery(accounting, billingUsageGate)
            .AdoptAsync(session, exchange.Id, cancellationToken);
        if (operation.Status is "response_persisted" or "commit_pending")
        {
            await new AiAccountingRecoveryProcessor(accounting, billingUsageGate).TryRecoverAsync(operation.Id, cancellationToken);
            db.ChangeTracker.Clear();
            var current = await db.AiConversationExchanges.AsNoTracking().SingleOrDefaultAsync(item => item.Id == exchange.Id, cancellationToken);
            if (current?.Status == ExchangeCompletedStatus)
                return await ReadCompletedAsync(session, exchange.Id, includeHistory, cancellationToken);
        }
        var terminal = operation.Status is "released" or "reconciliation_required";
        throw new AiConversationConflictException(terminal ? "ai_execution_unknown" : "ai_request_in_progress",
            terminal ? "Execution was interrupted. Verify the workspace before sending a new request."
                : "This AI request is awaiting processing or accounting recovery. Check its status later.");
    }

    private async Task<SendAiConversationMessageResponseDto> ReadCompletedAsync(WorkspaceSession session,
        long exchangeId, bool includeHistory, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var exchange = await db.AiConversationExchanges.AsNoTracking().SingleAsync(item => item.Id == exchangeId, cancellationToken);
        return await LoadExchangeResponseAsync(db, session, exchange, cancellationToken, includeHistory);
    }
}
