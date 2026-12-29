using System.Text.Json;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    public Task<CollectionPageResult<AiConversationActionDto>> ReadActionsAsync(
        CollectionPageRead read,
        long conversationId,
        AiActionPageFilters filters,
        CancellationToken cancellationToken) =>
        ReadAsync(read, async db =>
        {
            RequireChild(await db.AiConversations.AnyAsync(conversation => conversation.Id == conversationId &&
                conversation.WorkspaceId == read.WorkspaceId && conversation.UserProfileId == read.AccountId, cancellationToken));
            var query = db.AiConversationActions.AsNoTracking().Where(action => action.ConversationMessage!.ConversationId == conversationId &&
                action.ConversationMessage.Conversation!.WorkspaceId == read.WorkspaceId &&
                action.ConversationMessage.Conversation.UserProfileId == read.AccountId && (!filters.AutoAppliedOnly || action.IsAutoApplied));
            query = filters.Status == "recoverable"
                ? query.Where(action => action.Status == "pending" || action.Status == "executing" || action.Status == "execution_unknown")
                : query.Where(action => action.Status == filters.Status);

            var count = read.After is null ? await query.LongCountAsync(cancellationToken) : (long?)null;

            var position = read.After;

            if (position is null && (filters.AnchorActionId ?? filters.BeforeActionId) is { } anchorId)
            {
                if (!await query.AnyAsync(action => action.Id == anchorId, cancellationToken))
                {
                    throw Changed();
                }

                position = new(anchorId);
            }

            var backward = filters.BeforeActionId.HasValue;
            var inclusive = read.After is null && filters.AnchorActionId.HasValue;

            if (position is { } after)
            {
                query = backward ? query.Where(action => action.Id < after.Id)
                    : query.Where(action => action.Id > after.Id || (inclusive && action.Id == after.Id));
            }

            var ordered = backward ? query.OrderByDescending(action => action.Id) : query.OrderBy(action => action.Id);

            var items = await ordered.Take(read.PageSize + 1).ToListAsync(cancellationToken);

            var sliced = Slice(items.Select(ActionDto).ToList(), read.PageSize, action => new(action.Id), count);

            return backward ? ReverseDiscoverySlice(sliced) : sliced;
        }, cancellationToken);

    public Task<CollectionPageResult<TaskListItemDto>> ReadListItemsAsync(
        CollectionPageRead read,
        int listId,
        TaskListItemSearchOptions options,
        CancellationToken cancellationToken,
        int? anchorItemId = null,
        int? beforeItemId = null) =>
        ReadAsync(read, async db =>
        {
            RequireChild(await db.Lists.AnyAsync(list => list.Id == listId && list.WorkspaceId == read.WorkspaceId, cancellationToken));
            var query = FilterListItems(db, db.ListItems.AsNoTracking().Where(item =>
                item.ListId == listId && item.List!.WorkspaceId == read.WorkspaceId), options);

            var count = read.After is null ? await query.LongCountAsync(cancellationToken) : (long?)null;

            ListItemPageCountsDto? totals = null;

            if (read.After is null)
            {
                var completed = await query.LongCountAsync(item => item.IsCompleted, cancellationToken);
                long? dueToday = null;

                if (options.DueTodayFrom.HasValue)
                {
                    var start = options.DueTodayFrom.Value;
                    var end = options.DueTodayTo!.Value;
                    var startTicks = start.UtcTicks;
                    var endTicks = end.UtcTicks;
                    dueToday = db.Database.IsSqlite()
                        ? await query.LongCountAsync(item => SqliteDateFunctions.UtcTicks(item.DueAt) >= startTicks && SqliteDateFunctions.UtcTicks(item.DueAt) < endTicks, cancellationToken)
                        : await query.LongCountAsync(item => item.DueAt >= start && item.DueAt < end, cancellationToken);
                }

                totals = new(count!.Value - completed, completed, dueToday);
            }

            if (options.Order == TaskListItemPageOrder.Due)
            {
                return await ReadDueListItemsAsync(db, query, read, anchorItemId, beforeItemId, count, totals, cancellationToken);
            }

            var position = read.After;

            if (position is null && (anchorItemId ?? beforeItemId) is { } anchorId)
            {
                var anchor = await query.Where(item => item.Id == anchorId)
                    .Select(item => new { item.Id, item.SortOrder }).SingleOrDefaultAsync(cancellationToken)
                    ?? throw MissingChildAnchor();
                position = new(anchor.Id, Order: anchor.SortOrder);
            }

            var backward = beforeItemId.HasValue;
            var inclusive = read.After is null && anchorItemId.HasValue;

            var items = await OrderManualListItems(query, position, backward, inclusive).Take(read.PageSize + 1).ToListAsync(cancellationToken);

            var sliced = Slice(items.Select(item => item.ToDto()).ToList(), read.PageSize, item => new(item.Id, Order: item.SortOrder), count, itemCounts: totals);

            return backward
                ? ((IReadOnlyList<TaskListItemDto>)sliced.Items.Reverse().ToArray(), sliced.Next, sliced.Count, sliced.Counts, sliced.ItemCounts)
                : sliced;
        }, cancellationToken);

    private static IOrderedQueryable<TaskListItemEntity> OrderManualListItems(
        IQueryable<TaskListItemEntity> query,
        PagePosition? position,
        bool backward,
        bool inclusive)
    {
        if (position is not null)
        {
            query = backward
                ? query.Where(item => item.SortOrder < position.Order || (item.SortOrder == position.Order && item.Id < position.Id))
                : query.Where(item => item.SortOrder > position.Order ||
                    (item.SortOrder == position.Order && (item.Id > position.Id || (inclusive && item.Id == position.Id))));
        }

        return backward
            ? query.OrderByDescending(item => item.SortOrder).ThenByDescending(item => item.Id)
            : query.OrderBy(item => item.SortOrder).ThenBy(item => item.Id);
    }

    public Task<CollectionPageResult<AiConversationMessageDto>> ReadMessagesAsync(
        CollectionPageRead read,
        long conversationId,
        CancellationToken cancellationToken,
        long? anchorMessageId = null,
        long? beforeMessageId = null) =>
        ReadAsync(read, async db =>
        {
            RequireChild(await db.AiConversations.AnyAsync(conversation => conversation.Id == conversationId &&
                conversation.WorkspaceId == read.WorkspaceId && conversation.UserProfileId == read.AccountId, cancellationToken));
            var query = db.AiConversationMessages.AsNoTracking().Where(message => message.ConversationId == conversationId &&
                message.Conversation!.WorkspaceId == read.WorkspaceId && message.Conversation.UserProfileId == read.AccountId);

            var count = read.After is null ? await query.LongCountAsync(cancellationToken) : (long?)null;

            var position = read.After;

            if (position is null && (anchorMessageId ?? beforeMessageId) is { } anchorId)
            {
                var anchor = await query.Where(message => message.Id == anchorId)
                    .Select(message => new { message.Id, message.CreatedAt })
                    .SingleOrDefaultAsync(cancellationToken) ?? throw MissingChildAnchor();
                position = new(anchor.Id, Time: anchor.CreatedAt);
            }

            var backward = beforeMessageId.HasValue;
            var inclusive = read.After is null && anchorMessageId.HasValue;

            var ordered = OrderMessages(db, query, position, backward, inclusive);

            var items = await ordered.Take(read.PageSize + 1).Include(message => message.Actions).ToListAsync(cancellationToken);

            var sliced = Slice(items.Select(MessageDto).ToList(), read.PageSize, message => new(message.Id, Time: message.CreatedAt), count);

            return backward
                ? ((IReadOnlyList<AiConversationMessageDto>)sliced.Items.Reverse().ToArray(), sliced.Next, sliced.Count, sliced.Counts, sliced.ItemCounts)
                : sliced;
        }, cancellationToken);

    private static IOrderedQueryable<AiConversationMessageEntity> OrderMessages(
        KanbanDbContext db,
        IQueryable<AiConversationMessageEntity> query,
        PagePosition? position,
        bool backward,
        bool inclusive)
    {
        if (position is not null)
        {
            RequireTime(position);
            query = db.Database.IsSqlite()
                ? SeekSqliteMessages(query, position, backward, inclusive)
                : SeekMessages(query, position, backward, inclusive);
        }

        if (db.Database.IsSqlite())
        {
            return backward
                ? query.OrderBy(message => SqliteDateFunctions.UtcTicks(message.CreatedAt)).ThenBy(message => message.Id)
                : query.OrderByDescending(message => SqliteDateFunctions.UtcTicks(message.CreatedAt)).ThenByDescending(message => message.Id);
        }

        return backward
            ? query.OrderBy(message => message.CreatedAt).ThenBy(message => message.Id)
            : query.OrderByDescending(message => message.CreatedAt).ThenByDescending(message => message.Id);
    }

    private static IQueryable<AiConversationMessageEntity> SeekMessages(
        IQueryable<AiConversationMessageEntity> query,
        PagePosition position,
        bool backward,
        bool inclusive) => backward
            ? query.Where(message => message.CreatedAt > position.Time || (message.CreatedAt == position.Time && message.Id > position.Id))
            : query.Where(message => message.CreatedAt < position.Time ||
                (message.CreatedAt == position.Time && (message.Id < position.Id || (inclusive && message.Id == position.Id))));

    private static IQueryable<AiConversationMessageEntity> SeekSqliteMessages(
        IQueryable<AiConversationMessageEntity> query,
        PagePosition position,
        bool backward,
        bool inclusive) => backward
            ? query.Where(message => SqliteDateFunctions.UtcTicks(message.CreatedAt) > SqliteDateFunctions.UtcTicks(position.Time) ||
                (SqliteDateFunctions.UtcTicks(message.CreatedAt) == SqliteDateFunctions.UtcTicks(position.Time) && message.Id > position.Id))
            : query.Where(message => SqliteDateFunctions.UtcTicks(message.CreatedAt) < SqliteDateFunctions.UtcTicks(position.Time) ||
                (SqliteDateFunctions.UtcTicks(message.CreatedAt) == SqliteDateFunctions.UtcTicks(position.Time) &&
                    (message.Id < position.Id || (inclusive && message.Id == position.Id))));

    private static IQueryable<TaskListItemEntity> FilterListDates(
        KanbanDbContext db,
        IQueryable<TaskListItemEntity> query,
        TaskListItemSearchOptions options)
    {
        if (db.Database.IsSqlite())
        {
            if (options.From.HasValue)
            {
                query = query.Where(item => item.DueAt == null || SqliteDateFunctions.UtcTicks(item.DueAt) >= SqliteDateFunctions.UtcTicks(options.From));
            }

            if (options.To.HasValue)
            {
                query = query.Where(item => item.DueAt == null || SqliteDateFunctions.UtcTicks(item.DueAt) <= SqliteDateFunctions.UtcTicks(options.To));
            }

            if (options.ExclusiveBefore.HasValue)
            {
                query = query.Where(item => item.DueAt == null || SqliteDateFunctions.UtcTicks(item.DueAt) < SqliteDateFunctions.UtcTicks(options.ExclusiveBefore));
            }
        }
        else
        {
            if (options.From.HasValue)
            {
                query = query.Where(item => item.DueAt == null || item.DueAt >= options.From);
            }

            if (options.To.HasValue)
            {
                query = query.Where(item => item.DueAt == null || item.DueAt <= options.To);
            }

            if (options.ExclusiveBefore.HasValue)
            {
                query = query.Where(item => item.DueAt == null || item.DueAt < options.ExclusiveBefore);
            }
        }

        return query;
    }

    private static AiConversationMessageDto MessageDto(AiConversationMessageEntity message) => new()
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
        Actions = message.Actions.OrderBy(action => action.CreatedAt).ThenBy(action => action.Id).Select(ActionDto).ToList()
    };

    private static AiConversationActionDto ActionDto(AiConversationActionEntity action)
    {
        using var arguments = JsonDocument.Parse(string.IsNullOrWhiteSpace(action.ArgumentsJson) ? "{}" : action.ArgumentsJson);

        return new()
        {
            Id = action.Id,
            ConversationMessageId = action.ConversationMessageId,
            Name = action.Name,
            Description = action.Description,
            Arguments = arguments.RootElement.Clone(),
            Status = action.Status,
            ResultContent = action.ResultContent,
            Success = action.Success,
            IsAutoApplied = action.IsAutoApplied,
            CreatedAt = action.CreatedAt,
            ExecutionStartedAt = action.ExecutionStartedAt,
            AppliedAt = action.AppliedAt
        };
    }

    private static void RequireChild(bool exists)
    {
        if (!exists)
        {
            throw new CollectionPageException("paging_resource_not_found", "The requested collection was not found.");
        }
    }

    private static void RequireTime(PagePosition position)
    {
        if (position.Time is null)
        {
            throw new CollectionPageException("paging_cursor_invalid", "The page cursor is invalid.");
        }
    }
}
