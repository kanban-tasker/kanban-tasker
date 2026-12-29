using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

/// <summary>Set-based order maintenance under the caller's workspace mutation transaction.</summary>
public static class ColumnPositionQueries
{
    public static async Task MoveAsync(KanbanDbContext db, int boardId, int columnId,
        ColumnPositionRequestDto request, CancellationToken cancellationToken, bool normalize = true)
    {
        if (request.Direction is not null && (request.Direction is not (-1 or 1)
                || request.BeforeColumnId is not null || request.AfterColumnId is not null)
            || request.BeforeColumnId == columnId || request.AfterColumnId == columnId
            || request.BeforeColumnId is not null && request.BeforeColumnId == request.AfterColumnId)
            throw Invalid();

        if (normalize) await NormalizeAsync(db, boardId, cancellationToken);
        var columns = db.Columns.AsNoTracking().Where(row => row.BoardId == boardId);
        var moved = await columns.SingleAsync(row => row.Id == columnId, cancellationToken);
        var target = request.Direction is int direction
            ? await DirectionTargetAsync(columns, moved.Position, direction, cancellationToken)
            : await NeighborTargetAsync(columns, moved, request, cancellationToken);
        if (target is null || target == moved.Position) return;

        if (target < moved.Position)
            await db.Columns.Where(row => row.BoardId == boardId && row.Position >= target && row.Position < moved.Position)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.Position, row => row.Position + 1), cancellationToken);
        else
            await db.Columns.Where(row => row.BoardId == boardId && row.Position > moved.Position && row.Position <= target)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.Position, row => row.Position - 1), cancellationToken);
        await db.Columns.Where(row => row.BoardId == boardId && row.Id == columnId)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Position, target.Value), cancellationToken);
    }

    private static Task<int?> DirectionTargetAsync(IQueryable<ColumnEntity> columns, int position, int direction,
        CancellationToken cancellationToken) => direction < 0
        ? columns.Where(row => row.Position < position).OrderByDescending(row => row.Position)
            .Select(row => (int?)row.Position).FirstOrDefaultAsync(cancellationToken)
        : columns.Where(row => row.Position > position).OrderBy(row => row.Position)
            .Select(row => (int?)row.Position).FirstOrDefaultAsync(cancellationToken);

    private static async Task<int?> NeighborTargetAsync(IQueryable<ColumnEntity> columns, ColumnEntity moved,
        ColumnPositionRequestDto request, CancellationToken cancellationToken)
    {
        var siblings = columns.Where(row => row.Id != moved.Id);
        ColumnEntity? before = null;
        ColumnEntity? after = null;
        if (request.BeforeColumnId is int beforeId)
            before = await siblings.SingleOrDefaultAsync(row => row.Id == beforeId, cancellationToken) ?? throw Invalid();
        if (request.AfterColumnId is int afterId)
            after = await siblings.SingleOrDefaultAsync(row => row.Id == afterId, cancellationToken) ?? throw Invalid();
        if (before is not null && after is not null)
        {
            var next = await siblings.Where(row => row.Position > after.Position).OrderBy(row => row.Position)
                .Select(row => (int?)row.Id).FirstOrDefaultAsync(cancellationToken);
            if (next != before.Id) throw Invalid();
        }
        if (before is not null) return before.Position > moved.Position ? before.Position - 1 : before.Position;
        if (after is not null) return after.Position < moved.Position ? after.Position + 1 : after.Position;
        return await siblings.MaxAsync(row => (int?)row.Position, cancellationToken) ?? moved.Position;
    }

    public static Task<int> NormalizeAsync(KanbanDbContext db, int boardId, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Column ordering requires a workspace mutation transaction.");
        if (db.Database.IsSqlServer())
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                WITH ranked AS (SELECT [Id], CAST(ROW_NUMBER() OVER(ORDER BY [Position], [Id]) - 1 AS int) AS ordinal
                    FROM [Columns] WHERE [BoardId] = {boardId})
                UPDATE target SET [Position] = ranked.ordinal FROM [Columns] target
                    INNER JOIN ranked ON ranked.[Id] = target.[Id] WHERE target.[Position] <> ranked.ordinal;
                """, cancellationToken);
        if (db.Database.IsNpgsql() || db.Database.IsSqlite())
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                WITH ranked AS (SELECT "Id", CAST(ROW_NUMBER() OVER(ORDER BY "Position", "Id") - 1 AS integer) AS ordinal
                    FROM "Columns" WHERE "BoardId" = {boardId})
                UPDATE "Columns" SET "Position" = (SELECT ordinal FROM ranked WHERE ranked."Id" = "Columns"."Id")
                    WHERE "BoardId" = {boardId} AND "Position" <> (SELECT ordinal FROM ranked WHERE ranked."Id" = "Columns"."Id");
                """, cancellationToken);
        throw new NotSupportedException("Column ordering is not supported by this database provider.");
    }

    private static CollectionPageException Invalid() => new("paging_request_invalid", "Choose adjacent columns from this board.");
}
