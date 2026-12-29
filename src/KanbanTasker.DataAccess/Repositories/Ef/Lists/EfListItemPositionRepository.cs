using System.Globalization;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfListItemPositionRepository(IDbContextFactory<KanbanDbContext> factory) : IListItemPositionRepository
{
    public async Task<TaskListItemDto> MoveAsync(int accountId, int workspaceId, int listId, int itemId, MoveListItemRequestDto request, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var members = await ProfileMutationLock.GetWorkspaceProfileIdsAsync(db, workspaceId, cancellationToken);
        if (!members.Contains(accountId)) throw Missing();
        await using var transaction = await ProfileMutationLock.BeginAsync(db, members, cancellationToken);
        await ProfileMutationLock.RequireActiveActorAsync(db, accountId, cancellationToken);
        var currentMembers = await ProfileMutationLock.GetWorkspaceProfileIdsAsync(db, workspaceId, cancellationToken);
        if (!members.SequenceEqual(currentMembers)) throw Changed();
        if (!await db.Lists.AnyAsync(list => list.Id == listId && list.WorkspaceId == workspaceId && list.ArchivedAt == null &&
                list.Workspace!.ArchivedAt == null && list.Workspace.DeletionToken == null, cancellationToken)) throw Missing();
        var scope = $"workspace:{workspaceId}";
        var revision = await db.CollectionRevisions.Where(row => row.Scope == scope).Select(row => (long?)row.Revision).SingleOrDefaultAsync(cancellationToken);
        if (revision?.ToString(CultureInfo.InvariantCulture) != request.CollectionVersion) throw Changed();
        var item = await db.ListItems.SingleOrDefaultAsync(row => row.Id == itemId && row.ListId == listId && row.ArchivedAt == null, cancellationToken)
            ?? throw Missing();
        var others = db.ListItems.Where(row => row.ListId == listId && row.ArchivedAt == null && row.Id != itemId);
        if (request.Direction.HasValue)
        {
            var resolved = await ResolveDirectionAsync(others, item, request.Direction.Value, cancellationToken);
            if (resolved is null)
            {
                return await TagDisplayProjection.PopulateAsync(db, workspaceId, item.ToDto(), cancellationToken);
            }
            request = resolved;
        }
        var neighbors = await ReadNeighborsAsync(others, request, cancellationToken);
        if (NeedsNormalization(neighbors))
        {
            await NormalizeAsync(db, listId, cancellationToken);
            db.ChangeTracker.Clear();
            item = await db.ListItems.SingleAsync(row => row.Id == itemId, cancellationToken);
            neighbors = await ReadNeighborsAsync(others, request, cancellationToken);
        }
        var position = await AllocatePositionAsync(others, neighbors, cancellationToken);
        item.SortOrder = position;
        item.UpdatedAt = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, cancellationToken));
        await db.SaveChangesAsync(cancellationToken);
        var moved = await TagDisplayProjection.PopulateAsync(db, workspaceId, item.ToDto(), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return moved;
    }

    private static async Task<MoveListItemRequestDto?> ResolveDirectionAsync(
        IQueryable<TaskListItemEntity> others, TaskListItemEntity item, int direction, CancellationToken cancellationToken)
    {
        var target = direction < 0
            ? await others.Where(row => row.SortOrder < item.SortOrder || (row.SortOrder == item.SortOrder && row.Id < item.Id))
                .OrderByDescending(row => row.SortOrder).ThenByDescending(row => row.Id).AsNoTracking().FirstOrDefaultAsync(cancellationToken)
            : await others.Where(row => row.SortOrder > item.SortOrder || (row.SortOrder == item.SortOrder && row.Id > item.Id))
                .OrderBy(row => row.SortOrder).ThenBy(row => row.Id).AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        if (target is null) return null;
        if (direction < 0)
        {
            var predecessor = await others.Where(row => row.SortOrder < target.SortOrder || (row.SortOrder == target.SortOrder && row.Id < target.Id))
                .OrderByDescending(row => row.SortOrder).ThenByDescending(row => row.Id).Select(row => (int?)row.Id).FirstOrDefaultAsync(cancellationToken);
            return new() { BeforeItemId = target.Id, AfterItemId = predecessor };
        }
        var successor = await others.Where(row => row.SortOrder > target.SortOrder || (row.SortOrder == target.SortOrder && row.Id > target.Id))
            .OrderBy(row => row.SortOrder).ThenBy(row => row.Id).Select(row => (int?)row.Id).FirstOrDefaultAsync(cancellationToken);
        return new() { BeforeItemId = successor, AfterItemId = target.Id };
    }

    private static async Task<Neighbors> ReadNeighborsAsync(IQueryable<TaskListItemEntity> others, MoveListItemRequestDto request, CancellationToken cancellationToken)
    {
        var before = request.BeforeItemId.HasValue
            ? await others.AsNoTracking().SingleOrDefaultAsync(row => row.Id == request.BeforeItemId, cancellationToken) ?? throw Changed()
            : null;
        var after = request.AfterItemId.HasValue
            ? await others.AsNoTracking().SingleOrDefaultAsync(row => row.Id == request.AfterItemId, cancellationToken) ?? throw Changed()
            : null;
        var candidates = after is null ? others : others.Where(row => row.SortOrder > after.SortOrder || (row.SortOrder == after.SortOrder && row.Id > after.Id));
        var successor = await candidates.OrderBy(row => row.SortOrder).ThenBy(row => row.Id).Select(row => (int?)row.Id).FirstOrDefaultAsync(cancellationToken);
        if (successor != before?.Id) throw Changed();
        return new(before, after);
    }

    private static bool NeedsNormalization(Neighbors neighbors) =>
        neighbors.After?.SortOrder == int.MaxValue || neighbors.Before?.SortOrder == int.MaxValue ||
        (neighbors.After is not null && neighbors.Before is not null && neighbors.Before.SortOrder <= neighbors.After.SortOrder);

    private static async Task<int> AllocatePositionAsync(IQueryable<TaskListItemEntity> others, Neighbors neighbors, CancellationToken cancellationToken)
    {
        if (neighbors.Before is null) return (neighbors.After?.SortOrder ?? -1) + 1;
        if (neighbors.After is null && neighbors.Before.SortOrder > 0) return neighbors.Before.SortOrder - 1;
        if (neighbors.After is not null && (long)neighbors.Before.SortOrder - neighbors.After.SortOrder > 1)
            return neighbors.After.SortOrder + (int)(((long)neighbors.Before.SortOrder - neighbors.After.SortOrder) / 2);
        var target = neighbors.Before.SortOrder;
        if (await others.AnyAsync(row => row.SortOrder == int.MaxValue, cancellationToken))
            throw new CollectionPageException("paging_collection_changed", "List positions require normalization. Refresh and retry.");
        await others.Where(row => row.SortOrder >= target).ExecuteUpdateAsync(setters => setters
            .SetProperty(row => row.SortOrder, row => row.SortOrder + 1), cancellationToken);
        return target;
    }

    private static Task NormalizeAsync(KanbanDbContext db, int listId, CancellationToken cancellationToken)
    {
        FormattableString sql = db.Database.ProviderName switch
        {
            "Npgsql.EntityFrameworkCore.PostgreSQL" => $"""
                WITH ordered AS (SELECT "Id", (row_number() OVER (ORDER BY "SortOrder", "Id") - 1)::integer AS position
                  FROM "ListItems" WHERE "ListId" = {listId} AND "ArchivedAt" IS NULL)
                UPDATE "ListItems" AS item SET "SortOrder" = ordered.position FROM ordered WHERE item."Id" = ordered."Id";
                """,
            "Microsoft.EntityFrameworkCore.SqlServer" => $"""
                WITH ordered AS (SELECT [Id], CAST(row_number() OVER (ORDER BY [SortOrder], [Id]) - 1 AS int) AS position
                  FROM [ListItems] WHERE [ListId] = {listId} AND [ArchivedAt] IS NULL)
                UPDATE item SET [SortOrder] = ordered.position FROM [ListItems] AS item INNER JOIN ordered ON item.[Id] = ordered.[Id];
                """,
            _ => $"""
                WITH ordered AS (SELECT "Id", row_number() OVER (ORDER BY "SortOrder", "Id") - 1 AS position
                  FROM "ListItems" WHERE "ListId" = {listId} AND "ArchivedAt" IS NULL)
                UPDATE "ListItems" SET "SortOrder" = (SELECT position FROM ordered WHERE ordered."Id" = "ListItems"."Id")
                  WHERE "Id" IN (SELECT "Id" FROM ordered);
                """
        };
        return db.Database.ExecuteSqlInterpolatedAsync(sql, cancellationToken);
    }

    private sealed record Neighbors(TaskListItemEntity? Before, TaskListItemEntity? After);

    private static CollectionPageException Missing() => new("paging_resource_not_found", "The list item was not found.");
    private static CollectionPageException Changed() => new("paging_collection_changed", "The list order changed. Refresh and retry.");
}
