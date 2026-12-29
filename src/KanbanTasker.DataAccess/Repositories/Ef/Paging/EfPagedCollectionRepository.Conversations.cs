using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    public Task<CollectionPageResult<AiConversationSummaryDto>> ReadConversationsAsync(
        CollectionPageRead read,
        CancellationToken cancellationToken,
        long? anchorConversationId = null,
        long? beforeConversationId = null) =>
        ReadAsync(read, async db =>
        {
            var query = db.AiConversations.AsNoTracking().Where(conversation =>
                conversation.WorkspaceId == read.WorkspaceId && conversation.UserProfileId == read.AccountId);

            var count = read.After is null ? await query.LongCountAsync(cancellationToken) : (long?)null;

            var position = read.After;

            if (position is null && (anchorConversationId ?? beforeConversationId) is { } anchorId)
            {
                var anchor = await query.Where(conversation => conversation.Id == anchorId)
                    .Select(conversation => new { conversation.Id, conversation.LastMessageAt })
                    .SingleOrDefaultAsync(cancellationToken) ?? throw MissingChildAnchor();
                position = new(anchor.Id, Time: anchor.LastMessageAt);
            }

            var backward = beforeConversationId.HasValue;
            var inclusive = read.After is null && anchorConversationId.HasValue;

            var ordered = OrderConversations(db, query, position, backward, inclusive);

            var items = await ordered.Take(read.PageSize + 1).Select(conversation => new AiConversationSummaryDto
            {
                Id = conversation.Id,
                WorkspaceId = conversation.WorkspaceId,
                BoardId = conversation.BoardId,
                Title = conversation.Title,
                CreatedAt = conversation.CreatedAt,
                UpdatedAt = conversation.UpdatedAt,
                LastMessageAt = conversation.LastMessageAt
            }).ToListAsync(cancellationToken);

            var sliced = Slice(items, read.PageSize, item => new(item.Id, Time: item.LastMessageAt), count);

            return backward
                ? ((IReadOnlyList<AiConversationSummaryDto>)sliced.Items.Reverse().ToArray(), sliced.Next, sliced.Count, sliced.Counts, sliced.ItemCounts)
                : sliced;
        }, cancellationToken);

    private static IOrderedQueryable<AiConversationEntity> OrderConversations(
        KanbanDbContext db,
        IQueryable<AiConversationEntity> query,
        PagePosition? position,
        bool backward,
        bool inclusive)
    {
        if (position is not null)
        {
            RequireTime(position);
            query = db.Database.IsSqlite()
                ? SeekSqliteConversations(query, position, backward, inclusive)
                : SeekConversations(query, position, backward, inclusive);
        }

        if (db.Database.IsSqlite())
        {
            return backward
                ? query.OrderBy(conversation => SqliteDateFunctions.UtcTicks(conversation.LastMessageAt)).ThenBy(conversation => conversation.Id)
                : query.OrderByDescending(conversation => SqliteDateFunctions.UtcTicks(conversation.LastMessageAt)).ThenByDescending(conversation => conversation.Id);
        }

        return backward
            ? query.OrderBy(conversation => conversation.LastMessageAt).ThenBy(conversation => conversation.Id)
            : query.OrderByDescending(conversation => conversation.LastMessageAt).ThenByDescending(conversation => conversation.Id);
    }

    private static IQueryable<AiConversationEntity> SeekConversations(
        IQueryable<AiConversationEntity> query,
        PagePosition position,
        bool backward,
        bool inclusive) => backward
            ? query.Where(conversation => conversation.LastMessageAt > position.Time ||
                (conversation.LastMessageAt == position.Time && conversation.Id > position.Id))
            : query.Where(conversation => conversation.LastMessageAt < position.Time ||
                (conversation.LastMessageAt == position.Time && (conversation.Id < position.Id || (inclusive && conversation.Id == position.Id))));

    private static IQueryable<AiConversationEntity> SeekSqliteConversations(
        IQueryable<AiConversationEntity> query,
        PagePosition position,
        bool backward,
        bool inclusive) => backward
            ? query.Where(conversation => SqliteDateFunctions.UtcTicks(conversation.LastMessageAt) > SqliteDateFunctions.UtcTicks(position.Time) ||
                (SqliteDateFunctions.UtcTicks(conversation.LastMessageAt) == SqliteDateFunctions.UtcTicks(position.Time) && conversation.Id > position.Id))
            : query.Where(conversation => SqliteDateFunctions.UtcTicks(conversation.LastMessageAt) < SqliteDateFunctions.UtcTicks(position.Time) ||
                (SqliteDateFunctions.UtcTicks(conversation.LastMessageAt) == SqliteDateFunctions.UtcTicks(position.Time) &&
                    (conversation.Id < position.Id || (inclusive && conversation.Id == position.Id))));
}
