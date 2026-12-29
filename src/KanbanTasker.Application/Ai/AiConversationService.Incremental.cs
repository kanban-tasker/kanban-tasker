using KanbanTasker.Application.Workspaces;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Application.Ai;

public sealed partial class AiConversationService
{
    public async Task<AiConversationExchangeResultDto> SendIncrementalAsync(
        WorkspaceSession session, long conversationId, SendAiConversationMessageRequestDto request,
        CancellationToken cancellationToken = default)
    {
        RequireStableMessageIdentity(request.ClientMessageId);
        var result = await SendMessageCoreAsync(session, conversationId, request,
            includeConversationHistory: false, cancellationToken);
        return ToIncrementalResult(result);
    }

    public async Task<AiConversationExchangeStatusDto> GetExchangeStatusAsync(
        WorkspaceSession session, long conversationId, string clientMessageId,
        CancellationToken cancellationToken = default)
    {
        await EnsureAiAssistantEntitledAsync(session, cancellationToken);
        var identity = RequireStableMessageIdentity(clientMessageId);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await GetConversationEntityAsync(db, session, conversationId, cancellationToken);
        var exchange = await db.AiConversationExchanges.AsNoTracking().SingleOrDefaultAsync(item =>
            item.ConversationId == conversationId && item.ClientMessageId == identity, cancellationToken)
            ?? throw new KeyNotFoundException("AI exchange was not found.");

        var accounting = await db.AiAccountingOperations.AsNoTracking()
            .SingleOrDefaultAsync(item => item.ExchangeId == exchange.Id, cancellationToken);
        if (accounting?.Status is "reconciliation_required" or "released")
            return new(accounting.Status == "released" ? "execution_unknown" : "reconciliation_required",
                accounting.FailureCode, null, null);

        if (exchange.Status == ExchangeCompletedStatus)
        {
            var response = await LoadExchangeResponseAsync(db, session, exchange, cancellationToken,
                includeConversationHistory: false);
            return new("completed", string.Empty, null, ToIncrementalResult(response));
        }

        var retryAfter = exchange.Status is ExchangeProcessingStatus or ExchangeResponsePersistedStatus
            or ExchangeCommitPendingStatus or ExchangeReleasePendingStatus ? (int?)30 : null;
        return new(exchange.Status, exchange.FailureCode, retryAfter, null);
    }

    private static AiConversationExchangeResultDto ToIncrementalResult(SendAiConversationMessageResponseDto result) =>
        new(new AiConversationSummaryDto
        {
            Id = result.Conversation.Id,
            WorkspaceId = result.Conversation.WorkspaceId,
            BoardId = result.Conversation.BoardId,
            Title = result.Conversation.Title,
            CreatedAt = result.Conversation.CreatedAt,
            UpdatedAt = result.Conversation.UpdatedAt,
            LastMessageAt = result.Conversation.LastMessageAt
        }, result.UserMessage, result.AssistantMessage);

    private static string RequireStableMessageIdentity(string? identity)
    {
        if (string.IsNullOrWhiteSpace(identity) || identity.Trim().Length > 120)
            throw new ArgumentException("A client message identity of 1 to 120 characters is required.", nameof(identity));
        return identity.Trim();
    }
}
