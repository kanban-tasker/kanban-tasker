using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Application.Ai;

public sealed partial class AiConversationService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IAiAccountingPersistence accounting,
    IAiAssistantService aiAssistantService,
    IAiToolExecutor aiToolExecutor,
    IBillingFeatureGate billingFeatureGate,
    IDurableBillingUsageGate billingUsageGate,
    Region.IAiRegionalPolicy regionalPolicy) : IAiConversationService, IAiConversationMutationService
{
    private const string UserRole = "user";
    private const string AssistantRole = "assistant";
    private const string PendingStatus = "pending";
    private const string ExecutingStatus = "executing";
    private const string AppliedStatus = "applied";
    private const string FailedStatus = "failed";
    private const string ExecutionUnknownStatus = "execution_unknown";
    private const string ExchangeProcessingStatus = "processing";
    private const string ExchangeResponsePersistedStatus = "response_persisted";
    private const string ExchangeCommitPendingStatus = "commit_pending";
    private const string ExchangeCompletedStatus = "completed";
    private const string ExchangeReleasePendingStatus = "release_pending";
    private const string ExchangeFailedStatus = "failed";
    private static readonly TimeSpan ActionExecutionTimeout = TimeSpan.FromMinutes(5);

    public async Task<IReadOnlyList<AiConversationSummaryDto>> ListAsync(
        WorkspaceSession session,
        CancellationToken cancellationToken = default)
    {
        await EnsureAiAssistantEntitledAsync(session, cancellationToken);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var conversations = await db.AiConversations.AsNoTracking()
            .Where(conversation =>
                conversation.WorkspaceId == session.WorkspaceId &&
                conversation.UserProfileId == session.UserProfileId)
            .ToListAsync(cancellationToken);

        return conversations
            .OrderByDescending(conversation => conversation.LastMessageAt)
            .ThenByDescending(conversation => conversation.Id)
            .Take(100)
            .Select(conversation => ToSummaryDto(conversation))
            .ToList();
    }

    public async Task<AiConversationDetailDto> CreateAsync(
        WorkspaceSession session,
        CreateAiConversationRequestDto request,
        CancellationToken cancellationToken = default)
    {
        await EnsureAiAssistantEntitledAsync(session, cancellationToken);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await EnsureBoardInWorkspaceAsync(db, session.WorkspaceId, request.BoardId, cancellationToken);

        var now = DateTimeOffset.UtcNow;
        var entity = new AiConversationEntity
        {
            WorkspaceId = session.WorkspaceId,
            UserProfileId = session.UserProfileId,
            BoardId = request.BoardId,
            Title = NormalizeTitle(request.Title) ?? "New chat",
            CreatedAt = now,
            UpdatedAt = now,
            LastMessageAt = now
        };

        db.AiConversations.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        return await LoadDetailAsync(db, session, entity.Id, cancellationToken);
    }

    public async Task<AiConversationDetailDto> GetAsync(
        WorkspaceSession session,
        long conversationId,
        CancellationToken cancellationToken = default)
    {
        await EnsureAiAssistantEntitledAsync(session, cancellationToken);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await LoadDetailAsync(db, session, conversationId, cancellationToken);
    }

    public async Task DeleteAsync(
        WorkspaceSession session,
        long conversationId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await GetConversationEntityAsync(db, session, conversationId, cancellationToken);
        db.AiConversations.Remove(entity);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteAllForUserAsync(
        int userProfileId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var conversations = await db.AiConversations
            .Where(conversation => conversation.UserProfileId == userProfileId)
            .ToListAsync(cancellationToken);

        if (conversations.Count == 0)
        {
            return;
        }

        db.AiConversations.RemoveRange(conversations);
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task<SendAiConversationMessageResponseDto> SendMessageAsync(
        WorkspaceSession session,
        long conversationId,
        SendAiConversationMessageRequestDto request,
        CancellationToken cancellationToken = default) =>
        SendMessageCoreAsync(session, conversationId, request, includeConversationHistory: true, cancellationToken);

    private Task<SendAiConversationMessageResponseDto> SendMessageCoreAsync(
        WorkspaceSession session,
        long conversationId,
        SendAiConversationMessageRequestDto request,
        bool includeConversationHistory,
        CancellationToken cancellationToken) =>
        SendDurableAsync(session, conversationId, request, includeConversationHistory, cancellationToken);

    public async Task<ExecuteAiConversationActionResponseDto> ExecuteActionAsync(
        WorkspaceSession session,
        long conversationId,
        long actionId,
        CancellationToken cancellationToken = default)
    {
        await EnsureAiAssistantEntitledAsync(session, cancellationToken);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await GetConversationEntityAsync(db, session, conversationId, cancellationToken);
        var staleBefore = DateTimeOffset.UtcNow - ActionExecutionTimeout;
        var executingAction = await db.AiConversationActions.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == actionId && item.Status == ExecutingStatus
                && item.ConversationMessage != null && item.ConversationMessage.ConversationId == conversationId,
                cancellationToken);
        if (executingAction?.ExecutionStartedAt < staleBefore)
        {
            await db.AiConversationActions
                .Where(item =>
                    item.Id == actionId &&
                    item.ConversationMessage != null &&
                    item.ConversationMessage.ConversationId == conversationId &&
                    item.Status == ExecutingStatus &&
                    item.ExecutionToken == executingAction.ExecutionToken)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.Status, ExecutionUnknownStatus)
                    .SetProperty(item => item.Success, false)
                    .SetProperty(item => item.ResultContent, "Execution was interrupted. Verify the board before requesting this action again."),
                    cancellationToken);
        }

        var action = await db.AiConversationActions.AsNoTracking()
            .Include(item => item.ConversationMessage)
            .SingleOrDefaultAsync(item =>
                item.Id == actionId &&
                item.ConversationMessage != null &&
                item.ConversationMessage.ConversationId == conversationId,
                cancellationToken)
            ?? throw new KeyNotFoundException("AI action was not found.");

        if (action.Status is AppliedStatus or FailedStatus or ExecutionUnknownStatus)
        {
            return ToActionResponse(action);
        }

        if (action.Status == ExecutingStatus)
        {
            throw new AiConversationConflictException("ai_action_in_progress", "This AI action is already being applied.");
        }

        regionalPolicy.EnsureNewWorkAllowed();

        var executionToken = Guid.NewGuid().ToString("N");
        var executionStartedAt = DateTimeOffset.UtcNow;
        var claimed = await db.AiConversationActions
            .Where(item => item.Id == actionId && item.Status == PendingStatus)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, ExecutingStatus)
                .SetProperty(item => item.ExecutionToken, executionToken)
                .SetProperty(item => item.ExecutionStartedAt, executionStartedAt),
                cancellationToken);
        if (claimed != 1)
        {
            throw new AiConversationConflictException("ai_action_in_progress", "This AI action is already being applied.");
        }

        AiToolResult result;
        try
        {
            using var arguments = JsonDocument.Parse(action.ArgumentsJson);
            var scopedCall = AiToolCallWorkspaceScope.Apply(
                new AiToolCall(action.Name, arguments.RootElement.Clone()),
                session.WorkspaceId);
            result = await aiToolExecutor.ExecuteAsync(scopedCall, cancellationToken);
        }
        catch (Exception ex)
        {
            await FinalizeActionAsync(
                db,
                actionId,
                executionToken,
                FailedStatus,
                false,
                TrimTo(ex.Message, 4000),
                cancellationToken);
            throw;
        }

        await FinalizeActionAsync(
            db,
            actionId,
            executionToken,
            result.Success ? AppliedStatus : FailedStatus,
            result.Success,
            result.Content,
            cancellationToken);
        var finalized = await db.AiConversationActions.AsNoTracking().SingleAsync(item => item.Id == actionId, cancellationToken);

        // Initial execution, retries and reopened history must expose the same persisted result.
        return ToActionResponse(finalized);
    }

    private static async Task FinalizeActionAsync(
        KanbanDbContext db,
        long actionId,
        string executionToken,
        string status,
        bool success,
        string content,
        CancellationToken cancellationToken)
    {
        var safeContent = TrimTo(content, 4000);
        var appliedAt = DateTimeOffset.UtcNow;
        var updated = await db.AiConversationActions
            .Where(item =>
                item.Id == actionId &&
                item.Status == ExecutingStatus &&
                item.ExecutionToken == executionToken)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, status)
                .SetProperty(item => item.Success, success)
                .SetProperty(item => item.ResultContent, safeContent)
                .SetProperty(item => item.AppliedAt, appliedAt),
                cancellationToken);
        if (updated != 1)
        {
            throw new AiConversationConflictException(
                "ai_action_in_progress",
                "The AI action execution state changed before it could be finalized.");
        }
    }

    private static ExecuteAiConversationActionResponseDto ToActionResponse(AiConversationActionEntity action) => new()
    {
        Action = ToActionDto(action),
        Result = new AiConversationActionResultDto
        {
            Name = action.Name,
            Success = action.Success == true,
            Content = action.ResultContent
        }
    };

    private async Task EnsureAiAssistantEntitledAsync(WorkspaceSession session, CancellationToken cancellationToken)
    {
        var accountId = session.UserProfileId.ToString();
        await billingFeatureGate.EnsureWorkspaceAccessAllowedAsync(accountId, cancellationToken);
        await billingFeatureGate.EnsureAiAssistantAllowedAsync(accountId, cancellationToken);
    }


    private static void ApplyReservation(AiConversationExchangeEntity exchange, BillingUsageReservation reservation)
    {
        exchange.BillingReservationId = reservation.ReservationId;
        exchange.BillingMeterCode = reservation.MeterCode;
        exchange.BillingFeatureKey = reservation.FeatureKey;
        exchange.EstimatedQuantity = reservation.EstimatedQuantity;
        exchange.EstimatedInputTokens = reservation.EstimatedInputTokens;
        exchange.PricingPolicyVersion = reservation.PricingPolicyVersion;
        exchange.BillingEnabled = reservation.IsEnabled;
    }

    internal static BillingUsageReservation ToReservation(AiConversationExchangeEntity exchange, int userProfileId) => new(
        exchange.BillingReservationId,
        userProfileId.ToString(),
        exchange.BillingMeterCode,
        exchange.BillingFeatureKey,
        exchange.EstimatedQuantity,
        exchange.EstimatedInputTokens,
        exchange.PricingPolicyVersion,
        exchange.BillingEnabled);

    internal static async Task<AiConversationMessageEntity> GetExchangeAssistantMessageAsync(
        KanbanDbContext db,
        AiConversationExchangeEntity exchange,
        CancellationToken cancellationToken)
    {
        if (exchange.AssistantMessageId is not { } assistantMessageId)
        {
            throw new InvalidOperationException("The persisted AI exchange is missing its assistant message.");
        }

        return await db.AiConversationMessages
            .Include(message => message.Actions)
            .SingleAsync(message => message.Id == assistantMessageId, cancellationToken);
    }

    internal static AiChatResponse ToChatResponse(AiConversationMessageEntity assistant) => new(
        assistant.Content,
        assistant.Actions.Select(action =>
        {
            using var document = JsonDocument.Parse(action.ArgumentsJson);
            return new AiPendingAction(action.Name, action.Description, document.RootElement.Clone());
        }).ToList(),
        [],
        new AiUsageMetadata(
            assistant.InputTokens,
            assistant.OutputTokens,
            assistant.TotalTokens,
            assistant.Model,
            assistant.CachedInputTokens,
            assistant.CacheWriteTokens));

    private static async Task<SendAiConversationMessageResponseDto> LoadExchangeResponseAsync(
        KanbanDbContext db,
        WorkspaceSession session,
        AiConversationExchangeEntity exchange,
        CancellationToken cancellationToken,
        bool includeConversationHistory = true)
    {
        if (exchange.UserMessageId is not { } userMessageId || exchange.AssistantMessageId is not { } assistantMessageId)
        {
            throw new InvalidOperationException("The completed AI exchange is missing persisted messages.");
        }

        var messages = await db.AiConversationMessages.AsNoTracking()
            .Include(message => message.Actions)
            .Where(message => message.Id == userMessageId || message.Id == assistantMessageId)
            .ToListAsync(cancellationToken);
        var userMessage = messages.Single(message => message.Id == userMessageId);
        var assistantMessage = messages.Single(message => message.Id == assistantMessageId);
        return new SendAiConversationMessageResponseDto
        {
            Conversation = includeConversationHistory
                ? await LoadDetailAsync(db, session, exchange.ConversationId, cancellationToken)
                : ToDetailDto(await GetConversationEntityAsync(db, session, exchange.ConversationId, cancellationToken)),
            UserMessage = ToMessageDto(userMessage),
            AssistantMessage = ToMessageDto(assistantMessage)
        };
    }

    private static async Task<IReadOnlyList<AiChatMessage>> LoadHistoryMessagesAsync(
        KanbanDbContext db,
        long conversationId,
        CancellationToken cancellationToken)
    {
        var messages = await KanbanTasker.DataAccess.Queries.AiConversationHistoryQuery.ReadAsync(db, conversationId, cancellationToken);
        return messages
            .Select(message => new AiChatMessage(message.Role, message.Content))
            .ToList();
    }

    private static async Task<AiConversationDetailDto> LoadDetailAsync(
        KanbanDbContext db,
        WorkspaceSession session,
        long conversationId,
        CancellationToken cancellationToken)
    {
        var conversation = await db.AiConversations.AsNoTracking()
            .Include(item => item.Messages)
                .ThenInclude(message => message.Actions)
            .SingleOrDefaultAsync(item =>
                item.Id == conversationId &&
                item.WorkspaceId == session.WorkspaceId &&
                item.UserProfileId == session.UserProfileId,
                cancellationToken)
            ?? throw new KeyNotFoundException("AI conversation was not found.");

        return ToDetailDto(conversation);
    }

    private static async Task<AiConversationEntity> GetConversationEntityAsync(
        KanbanDbContext db,
        WorkspaceSession session,
        long conversationId,
        CancellationToken cancellationToken)
    {
        return await db.AiConversations.SingleOrDefaultAsync(item =>
                item.Id == conversationId &&
                item.WorkspaceId == session.WorkspaceId &&
                item.UserProfileId == session.UserProfileId,
                cancellationToken)
            ?? throw new KeyNotFoundException("AI conversation was not found.");
    }

    private static async Task EnsureBoardInWorkspaceAsync(
        KanbanDbContext db,
        int workspaceId,
        int? boardId,
        CancellationToken cancellationToken)
    {
        if (boardId is null)
        {
            return;
        }

        var exists = await db.Boards.AnyAsync(
            board => board.Id == boardId && board.WorkspaceId == workspaceId && board.ArchivedAt == null,
            cancellationToken);
        if (!exists)
        {
            throw new KeyNotFoundException("Board was not found.");
        }
    }

    private static AiConversationActionEntity ToActionEntity(AiPendingAction action) => new()
    {
        Name = action.Name,
        Description = action.Description,
        ArgumentsJson = action.Arguments.GetRawText(),
        IsAutoApplied = true,
        Status = PendingStatus,
        CreatedAt = DateTimeOffset.UtcNow
    };

    private static AiConversationSummaryDto ToSummaryDto(AiConversationEntity conversation) => new()
    {
        Id = conversation.Id,
        WorkspaceId = conversation.WorkspaceId,
        BoardId = conversation.BoardId,
        Title = conversation.Title,
        CreatedAt = conversation.CreatedAt,
        UpdatedAt = conversation.UpdatedAt,
        LastMessageAt = conversation.LastMessageAt
    };

    private static AiConversationDetailDto ToDetailDto(AiConversationEntity conversation)
    {
        var detail = new AiConversationDetailDto
        {
            Id = conversation.Id,
            WorkspaceId = conversation.WorkspaceId,
            BoardId = conversation.BoardId,
            Title = conversation.Title,
            CreatedAt = conversation.CreatedAt,
            UpdatedAt = conversation.UpdatedAt,
            LastMessageAt = conversation.LastMessageAt
        };

        detail.Messages = conversation.Messages
            .OrderBy(message => message.CreatedAt)
            .ThenBy(message => message.Id)
            .Select(ToMessageDto)
            .ToList();
        return detail;
    }

    private static AiConversationMessageDto ToMessageDto(AiConversationMessageEntity message) => new()
    {
        Id = message.Id,
        ConversationId = message.ConversationId,
        Role = message.Role,
        Content = message.Content,
        CreatedAt = message.CreatedAt,
        Provider = message.Provider,
        Model = message.Model,
        InputTokens = message.InputTokens,
        CachedInputTokens = message.CachedInputTokens,
        CacheWriteTokens = message.CacheWriteTokens,
        OutputTokens = message.OutputTokens,
        TotalTokens = message.TotalTokens,
        EstimatedCredits = message.EstimatedCredits,
        ChargedCredits = message.ChargedCredits,
        PricingPolicyVersion = message.PricingPolicyVersion,
        BillingReservationId = message.BillingReservationId,
        BillingUsageEventId = message.BillingUsageEventId,
        ClientMessageId = message.ClientMessageId,
        Actions = message.Actions
            .OrderBy(action => action.CreatedAt)
            .ThenBy(action => action.Id)
            .Select(ToActionDto)
            .ToList()
    };

    private static AiConversationActionDto ToActionDto(AiConversationActionEntity action)
    {
        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(action.ArgumentsJson) ? "{}" : action.ArgumentsJson);
        return new AiConversationActionDto
        {
            Id = action.Id,
            ConversationMessageId = action.ConversationMessageId,
            Name = action.Name,
            Description = action.Description,
            Arguments = document.RootElement.Clone(),
            Status = action.Status,
            ResultContent = action.ResultContent,
            Success = action.Success,
            IsAutoApplied = action.IsAutoApplied,
            CreatedAt = action.CreatedAt,
            ExecutionStartedAt = action.ExecutionStartedAt,
            AppliedAt = action.AppliedAt
        };
    }

    private static string NormalizeMessageContent(string content)
    {
        var trimmed = content.Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Message content is required.", nameof(content));
        }

        return trimmed.Length <= 16000
            ? trimmed
            : throw new ArgumentException("Message content must be 16000 characters or fewer.", nameof(content));
    }

    private static string NormalizeClientMessageId(string? clientMessageId) =>
        string.IsNullOrWhiteSpace(clientMessageId)
            ? Guid.NewGuid().ToString("N")
            : TrimTo(clientMessageId.Trim(), 120);

    private static string CreateRequestHash(
        string content,
        int? boardId,
        IReadOnlyList<AiConversationContextMessageDto> contextMessages)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Content = content,
            BoardId = boardId,
            Context = contextMessages.Select(message => new { message.Role, message.Content }).ToArray()
        });
        return "v2:" + Convert.ToBase64String(SHA256.HashData(payload))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static string CreateLegacyRequestHash(
        string content,
        int? boardId,
        IReadOnlyList<AiConversationContextMessageDto> contextMessages)
    {
        // Old rows lack a canonical input snapshot. Do not accept delimiter-bearing
        // legacy retries that can alias a different request; new rows use typed JSON.
        if (content.Contains('\0') || contextMessages.Any(message =>
            message.Role?.IndexOfAny(['\0', '\r', '\n']) >= 0 || message.Content?.Contains('\0') == true))
            return string.Empty;

        var builder = new StringBuilder()
            .Append(boardId?.ToString() ?? string.Empty)
            .Append('\n')
            .Append(content);
        foreach (var message in contextMessages)
        {
            builder.Append('\n').Append(message.Role).Append('\0').Append(message.Content);
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    private static string CreateBillingIdempotencyKey(
        int userProfileId,
        long conversationId,
        string clientMessageId,
        int attempt)
    {
        var input = $"{userProfileId}:{conversationId}:{clientMessageId}:{attempt}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
        return $"ai-chat:{hash}";
    }

    private static string? NormalizeTitle(string? title)
    {
        var trimmed = title?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return null;
        }

        return trimmed.Length <= 240 ? trimmed : trimmed[..240];
    }

    private static string CreateTitle(string content)
    {
        var firstLine = content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim()
            ?? "New chat";
        return firstLine.Length <= 64 ? firstLine : $"{firstLine[..61]}...";
    }

    private static string TrimTo(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
