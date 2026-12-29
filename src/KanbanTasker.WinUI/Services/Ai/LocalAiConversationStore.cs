using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Application.Ai;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.WinUI.Services.Ai;

public sealed class LocalAiConversationStore(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IAiAssistantService aiAssistantService,
    IAiToolExecutor aiToolExecutor,
    IWorkspaceSelectionService workspaceSelectionService) : IClientAiConversationStore
{
    private const string UserRole = "user";
    private const string AssistantRole = "assistant";
    private const string PendingStatus = "pending";
    private const string ExecutingStatus = "executing";
    private const string AppliedStatus = "applied";
    private const string FailedStatus = "failed";
    private const string ExecutionUnknownStatus = "execution_unknown";
    private static readonly TimeSpan ActionExecutionTimeout = TimeSpan.FromMinutes(5);

    public bool ShowsCreditMetadata => false;

    public async Task<IReadOnlyList<AiConversationSummaryDto>> ListAsync(CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null)
    {
        var workspaceId = await ResolveWorkspaceIdAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var conversations = await db.AiConversations.AsNoTracking()
            .Where(conversation => conversation.WorkspaceId == workspaceId && conversation.UserProfileId == null)
            .ToListAsync(cancellationToken);

        return conversations
            .OrderByDescending(conversation => conversation.LastMessageAt)
            .ThenByDescending(conversation => conversation.Id)
            .Take(100)
            .Select(conversation => ToSummaryDto(conversation))
            .ToList();
    }

    public async Task<AiConversationDetailDto> CreateAsync(
        int? boardId,
        string? title = null,
        CancellationToken cancellationToken = default,
        ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null)
    {
        var workspaceId = await ResolveWorkspaceIdAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var entity = new AiConversationEntity
        {
            WorkspaceId = workspaceId,
            UserProfileId = null,
            BoardId = boardId,
            Title = string.IsNullOrWhiteSpace(title) ? "New chat" : TrimTo(title.Trim(), 240),
            CreatedAt = now,
            UpdatedAt = now,
            LastMessageAt = now
        };

        db.AiConversations.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        return await LoadDetailAsync(db, workspaceId, entity.Id, cancellationToken);
    }

    public async Task<AiConversationDetailDto> GetAsync(long conversationId, CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null)
    {
        var workspaceId = await ResolveWorkspaceIdAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await LoadDetailAsync(db, workspaceId, conversationId, cancellationToken);
    }

    public async Task DeleteAsync(long conversationId, CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null)
    {
        var workspaceId = await ResolveWorkspaceIdAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await GetConversationEntityAsync(db, workspaceId, conversationId, cancellationToken);
        db.AiConversations.Remove(entity);
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task DeleteCloudHistoryAsync(CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null) =>
        Task.CompletedTask;

    public async Task<SendAiConversationMessageResponseDto> SendMessageAsync(
        long conversationId,
        string content,
        string clientMessageId,
        int? boardId,
        IReadOnlyList<AiConversationContextMessageDto> contextMessages,
        CancellationToken cancellationToken = default,
        ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null)
    {
        var workspaceId = await ResolveWorkspaceIdAsync(cancellationToken);
        var trimmed = NormalizeMessageContent(content);
        var normalizedClientMessageId = NormalizeClientMessageId(clientMessageId);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var conversation = await GetConversationEntityAsync(db, workspaceId, conversationId, cancellationToken);

        var requestHash = CreateRequestHash(trimmed, boardId, contextMessages);
        var exchange = await ClaimExchangeAsync(
            db,
            conversationId,
            normalizedClientMessageId,
            requestHash,
            boardId,
            cancellationToken);
        if (exchange.Status == "completed")
        {
            return await LoadExchangeResponseAsync(db, workspaceId, exchange, cancellationToken);
        }

        var persistedHistoryMessages = await db.AiConversationMessages.AsNoTracking()
            .Where(message => message.ConversationId == conversationId)
            .ToListAsync(cancellationToken);
        var history = persistedHistoryMessages
            .OrderBy(message => message.CreatedAt)
            .ThenBy(message => message.Id)
            .Take(80)
            .Select(message => new AiChatMessage(message.Role, message.Content))
            .ToList();
        var requestContextMessages = contextMessages
            .Where(message => !string.IsNullOrWhiteSpace(message.Role) && !string.IsNullOrWhiteSpace(message.Content))
            .Select(message => new AiChatMessage(message.Role, message.Content))
            .ToList();
        var requestMessages = requestContextMessages.Concat(history).Append(new AiChatMessage(UserRole, trimmed)).ToList();
        AiChatResponse response;
        try
        {
            response = await aiAssistantService.ChatAsync(
                new AiChatRequest(requestMessages, workspaceId.ToString(), boardId?.ToString() ?? conversation.BoardId?.ToString()),
                cancellationToken);
        }
        catch
        {
            exchange.Status = "failed";
            exchange.FailureCode = "ai_request_failed";
            exchange.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }

        var now = DateTimeOffset.UtcNow;
        if (conversation.Title == "New chat")
        {
            conversation.Title = CreateTitle(trimmed);
        }

        conversation.BoardId = boardId ?? conversation.BoardId;
        conversation.UpdatedAt = now;
        conversation.LastMessageAt = now;

        var userMessage = new AiConversationMessageEntity
        {
            ConversationId = conversation.Id,
            Role = UserRole,
            Content = trimmed,
            CreatedAt = now,
            ClientMessageId = normalizedClientMessageId
        };
        var assistantMessage = new AiConversationMessageEntity
        {
            ConversationId = conversation.Id,
            Role = AssistantRole,
            Content = response.AssistantMessage,
            CreatedAt = now.AddMilliseconds(1),
            Provider = "local",
            Model = response.Usage?.Model ?? string.Empty,
            InputTokens = response.Usage?.InputTokens,
            OutputTokens = response.Usage?.OutputTokens,
            TotalTokens = response.Usage?.TotalTokens
        };

        db.AiConversationMessages.Add(userMessage);
        db.AiConversationMessages.Add(assistantMessage);
        foreach (var action in response.PendingActions)
        {
            assistantMessage.Actions.Add(ToActionEntity(action));
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            await db.SaveChangesAsync(cancellationToken);
            exchange.UserMessageId = userMessage.Id;
            exchange.AssistantMessageId = assistantMessage.Id;
            exchange.Status = "completed";
            exchange.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        return await LoadExchangeResponseAsync(db, workspaceId, exchange, cancellationToken);
    }

    public async Task<ExecuteAiConversationActionResponseDto> ExecuteActionAsync(
        long conversationId,
        long actionId,
        CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null)
    {
        var workspaceId = await ResolveWorkspaceIdAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await GetConversationEntityAsync(db, workspaceId, conversationId, cancellationToken);
        var staleBefore = DateTimeOffset.UtcNow - ActionExecutionTimeout;
        var executingAction = await db.AiConversationActions.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == actionId && item.Status == ExecutingStatus, cancellationToken);
        if (executingAction?.ExecutionStartedAt < staleBefore)
        {
            await db.AiConversationActions
                .Where(item =>
                    item.Id == actionId &&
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

        if (action.Status is AppliedStatus or FailedStatus or ExecutionUnknownStatus or ExecutingStatus)
        {
            return ToActionResponse(action, action.Status == ExecutingStatus ? "This AI action is already being applied." : action.ResultContent);
        }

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
            action.Status = ExecutingStatus;
            return ToActionResponse(action, "This AI action is already being applied.");
        }

        AiToolResult result;
        try
        {
            using var arguments = JsonDocument.Parse(action.ArgumentsJson);
            var scopedCall = AiToolCallWorkspaceScope.Apply(
                new AiToolCall(action.Name, arguments.RootElement.Clone()),
                workspaceId);
            result = await aiToolExecutor.ExecuteAsync(scopedCall, cancellationToken);
        }
        catch (Exception ex)
        {
            await FinalizeActionAsync(db, actionId, executionToken, FailedStatus, false, ex.Message, cancellationToken);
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

        return new ExecuteAiConversationActionResponseDto
        {
            Action = ToActionDto(finalized),
            Result = ToActionResultDto(result)
        };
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
        await db.AiConversationActions
            .Where(item => item.Id == actionId && item.Status == ExecutingStatus && item.ExecutionToken == executionToken)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, status)
                .SetProperty(item => item.Success, success)
                .SetProperty(item => item.ResultContent, safeContent)
                .SetProperty(item => item.AppliedAt, appliedAt),
                cancellationToken);
    }

    private static ExecuteAiConversationActionResponseDto ToActionResponse(
        AiConversationActionEntity action,
        string content) => new()
    {
        Action = ToActionDto(action),
        Result = new AiConversationActionResultDto
        {
            Name = action.Name,
            Success = action.Success == true,
            Content = content
        }
    };

    private async Task<int> ResolveWorkspaceIdAsync(CancellationToken cancellationToken)
    {
        await workspaceSelectionService.InitializeAsync();
        if (workspaceSelectionService.CurrentWorkspaceId is { } selectedWorkspaceId)
        {
            return selectedWorkspaceId;
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Workspaces
            .Where(workspace => workspace.ArchivedAt == null)
            .OrderBy(workspace => workspace.Id)
            .Select(workspace => workspace.Id)
            .FirstAsync(cancellationToken);
    }

    private static async Task<AiConversationEntity> GetConversationEntityAsync(
        KanbanDbContext db,
        int workspaceId,
        long conversationId,
        CancellationToken cancellationToken)
    {
        return await db.AiConversations.SingleOrDefaultAsync(item =>
                item.Id == conversationId &&
                item.WorkspaceId == workspaceId &&
                item.UserProfileId == null,
                cancellationToken)
            ?? throw new KeyNotFoundException("AI conversation was not found.");
    }

    private static async Task<AiConversationDetailDto> LoadDetailAsync(
        KanbanDbContext db,
        int workspaceId,
        long conversationId,
        CancellationToken cancellationToken)
    {
        var conversation = await db.AiConversations.AsNoTracking()
            .Include(item => item.Messages)
                .ThenInclude(message => message.Actions)
            .SingleOrDefaultAsync(item =>
                item.Id == conversationId &&
                item.WorkspaceId == workspaceId &&
                item.UserProfileId == null,
                cancellationToken)
            ?? throw new KeyNotFoundException("AI conversation was not found.");

        return ToDetailDto(conversation);
    }

    private static async Task<AiConversationExchangeEntity> ClaimExchangeAsync(
        KanbanDbContext db,
        long conversationId,
        string clientMessageId,
        string requestHash,
        int? boardId,
        CancellationToken cancellationToken)
    {
        var exchange = await db.AiConversationExchanges.SingleOrDefaultAsync(item =>
            item.ConversationId == conversationId && item.ClientMessageId == clientMessageId,
            cancellationToken);
        if (exchange is null)
        {
            exchange = new AiConversationExchangeEntity
            {
                ConversationId = conversationId,
                ClientMessageId = clientMessageId,
                RequestHash = requestHash,
                BoardId = boardId,
                Status = "processing",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            db.AiConversationExchanges.Add(exchange);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return exchange;
            }
            catch (DbUpdateException)
            {
                db.Entry(exchange).State = EntityState.Detached;
                exchange = await db.AiConversationExchanges.SingleAsync(item =>
                    item.ConversationId == conversationId && item.ClientMessageId == clientMessageId,
                    cancellationToken);
            }
        }

        if (!string.Equals(exchange.RequestHash, requestHash, StringComparison.Ordinal) || exchange.BoardId != boardId)
        {
            throw new AiConversationConflictException(
                "ai_request_conflict",
                "This message request identifier was already used for different content.");
        }

        if (exchange.Status == "processing")
        {
            throw new AiConversationConflictException("ai_request_in_progress", "This AI request is already being processed.");
        }

        if (exchange.Status == "failed")
        {
            var previousAttempt = exchange.Attempt;
            db.Entry(exchange).State = EntityState.Detached;
            var claimed = await db.AiConversationExchanges
                .Where(item => item.Id == exchange.Id && item.Status == "failed" && item.Attempt == previousAttempt)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.Attempt, item => item.Attempt + 1)
                    .SetProperty(item => item.Status, "processing")
                    .SetProperty(item => item.FailureCode, string.Empty)
                    .SetProperty(item => item.UpdatedAt, DateTimeOffset.UtcNow),
                    cancellationToken);
            if (claimed != 1)
            {
                throw new AiConversationConflictException(
                    "ai_request_in_progress",
                    "This AI request retry is already being processed.");
            }

            exchange = await db.AiConversationExchanges.SingleAsync(item => item.Id == exchange.Id, cancellationToken);
        }

        return exchange;
    }

    private static async Task<SendAiConversationMessageResponseDto> LoadExchangeResponseAsync(
        KanbanDbContext db,
        int workspaceId,
        AiConversationExchangeEntity exchange,
        CancellationToken cancellationToken)
    {
        if (exchange.UserMessageId is not { } userMessageId || exchange.AssistantMessageId is not { } assistantMessageId)
        {
            throw new InvalidOperationException("The completed AI exchange is missing persisted messages.");
        }

        var messages = await db.AiConversationMessages.AsNoTracking()
            .Include(message => message.Actions)
            .Where(message => message.Id == userMessageId || message.Id == assistantMessageId)
            .ToListAsync(cancellationToken);
        return new SendAiConversationMessageResponseDto
        {
            Conversation = await LoadDetailAsync(db, workspaceId, exchange.ConversationId, cancellationToken),
            UserMessage = ToMessageDto(messages.Single(message => message.Id == userMessageId)),
            AssistantMessage = ToMessageDto(messages.Single(message => message.Id == assistantMessageId))
        };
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
        OutputTokens = message.OutputTokens,
        TotalTokens = message.TotalTokens,
        EstimatedCredits = message.EstimatedCredits,
        ChargedCredits = message.ChargedCredits,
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

    private static AiConversationActionResultDto ToActionResultDto(AiToolResult result) => new()
    {
        Name = result.Name,
        Success = result.Success,
        Content = result.Content
    };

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

    private static string CreateTitle(string content)
    {
        var firstLine = content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim()
            ?? "New chat";
        return firstLine.Length <= 64 ? firstLine : $"{firstLine[..61]}...";
    }

    private static string TrimTo(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
