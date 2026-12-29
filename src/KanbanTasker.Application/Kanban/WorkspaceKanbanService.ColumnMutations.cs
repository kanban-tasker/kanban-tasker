using System.Globalization;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Application.Kanban;

public sealed partial class WorkspaceKanbanService
{
    public Task<ColumnMutationResultDto> WriteColumnAsync(int workspaceId, int boardId, ColumnWriteRequestDto request,
        CancellationToken cancellationToken = default) => WithWorkspaceAsync(workspaceId,
        () => MutateColumnAsync(boardId, request.CollectionVersion, async db =>
        {
            var input = request.Column;
            if (input is null || input.Id < 0 || string.IsNullOrWhiteSpace(input.ColumnName) || input.ColumnName.Length > 120
                || input.MaxTaskLimit < 0 || !double.IsFinite(input.Width) || input.ColorHex?.Length > 16)
                throw InvalidColumnMutation("Provide valid column details.");
            var entity = input.Id == 0 ? new ColumnEntity { BoardId = boardId }
                : await RequireMutationColumnAsync(db, boardId, input.Id, cancellationToken);
            var oldName = entity.ColumnName;
            entity.ColumnName = await UniqueColumnNameAsync(db, boardId, input.Id, input.ColumnName.Trim(), cancellationToken);
            entity.MaxTaskLimit = input.MaxTaskLimit;
            entity.Width = input.Width <= 0 ? 260 : input.Width;
            entity.ColorHex = input.ColorHex ?? string.Empty;
            entity.IsArchive = input.IsArchive;
            entity.IsCompleted = input.IsCompleted;
            entity.IsFuture = input.IsFuture;
            if (input.Id == 0)
            {
                var maximum = await db.Columns.Where(row => row.BoardId == boardId).MaxAsync(row => (int?)row.Position, cancellationToken);
                if (maximum == int.MaxValue)
                {
                    await ColumnPositionQueries.NormalizeAsync(db, boardId, cancellationToken);
                    maximum = await db.Columns.Where(row => row.BoardId == boardId).MaxAsync(row => (int?)row.Position, cancellationToken);
                }
                entity.Position = checked((maximum ?? -1) + 1);
                db.Columns.Add(entity);
            }
            await db.SaveChangesAsync(cancellationToken);
            if (input.Id != 0 && !string.Equals(oldName, entity.ColumnName, StringComparison.Ordinal))
                await ColumnRenameQueries.RenameTasksAsync(db, boardId, oldName, entity.ColumnName, cancellationToken);
            return ToMutationColumn(entity);
        }, cancellationToken));

    public Task<ColumnMutationResultDto> MoveColumnAsync(int workspaceId, int boardId, int columnId,
        ColumnPositionRequestDto request, CancellationToken cancellationToken = default) => WithWorkspaceAsync(workspaceId,
        () => MutateColumnAsync(boardId, request.CollectionVersion, async db =>
        {
            await RequireMutationColumnAsync(db, boardId, columnId, cancellationToken);
            await ColumnPositionQueries.MoveAsync(db, boardId, columnId, request, cancellationToken);
            var updated = await db.Columns.AsNoTracking().SingleAsync(row => row.Id == columnId && row.BoardId == boardId, cancellationToken);
            return ToMutationColumn(updated);
        }, cancellationToken));

    public Task<ColumnMutationResultDto> RemoveColumnAsync(int workspaceId, int boardId, int columnId,
        ColumnDeleteRequestDto request, CancellationToken cancellationToken = default) => WithWorkspaceAsync(workspaceId,
        () => MutateColumnAsync(boardId, request.CollectionVersion, async db =>
        {
            var column = await RequireMutationColumnAsync(db, boardId, columnId, cancellationToken);
            var collation = PagingTextFunctions.Collation(db);
            var defaultName = await db.Columns.Where(row => row.BoardId == boardId && !string.IsNullOrWhiteSpace(row.ColumnName))
                .OrderBy(row => row.Position).ThenBy(row => row.Id).Select(row => row.ColumnName)
                .FirstOrDefaultAsync(cancellationToken) ?? "Open";
            var folded = await db.Columns.Where(row => row.Id == columnId)
                .Select(row => PagingTextFunctions.Fold(string.IsNullOrWhiteSpace(row.ColumnName) ? defaultName : row.ColumnName))
                .SingleAsync(cancellationToken);
            var tasks = db.Tasks.Where(row => row.BoardId == boardId
                && EF.Functions.Collate(PagingTextFunctions.Fold(
                    string.IsNullOrWhiteSpace(row.Category) ? defaultName : row.Category), collation) == folded);
            if (!request.DeleteTasks && await tasks.AnyAsync(cancellationToken))
                throw new KanbanOperationException(KanbanOperationException.ColumnNotEmpty,
                    "Delete the tasks in this column or explicitly include them when deleting the column.");
            if (request.DeleteTasks) await tasks.ExecuteDeleteAsync(cancellationToken);
            db.Columns.Remove(column);
            await db.SaveChangesAsync(cancellationToken);
            return null;
        }, cancellationToken));

    public Task<ColumnMutationResultDto> ReorderColumnsIncrementalAsync(int workspaceId, int boardId,
        ColumnOrderRequestDto request, CancellationToken cancellationToken = default) => WithWorkspaceAsync(workspaceId,
        () => MutateColumnAsync(boardId, request.CollectionVersion, async db =>
        {
            if (request.Moves is null || request.Moves.Count is < 1 or > 100 || request.Moves.Any(move => move is null || move.ColumnId <= 0))
                throw InvalidColumnMutation("Save between one and one hundred column moves at a time.");
            await ColumnPositionQueries.NormalizeAsync(db, boardId, cancellationToken);
            foreach (var move in request.Moves)
            {
                await RequireMutationColumnAsync(db, boardId, move.ColumnId, cancellationToken);
                await ColumnPositionQueries.MoveAsync(db, boardId, move.ColumnId,
                    new(request.CollectionVersion, move.BeforeColumnId, move.AfterColumnId, move.Direction), cancellationToken, normalize: false);
            }
            return null;
        }, cancellationToken));

    private async Task<ColumnMutationResultDto> MutateColumnAsync(int boardId, string revision,
        Func<KanbanDbContext, Task<ColumnDto?>> mutation, CancellationToken cancellationToken)
    {
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        if (!await db.Boards.AnyAsync(row => row.Id == boardId && row.WorkspaceId == session.WorkspaceId, cancellationToken))
            throw new WorkspaceException(WorkspaceException.NotFound, "The board was not found.");
        var scope = $"workspace:{session.WorkspaceId}";
        var current = await ReadColumnRevisionAsync(db, scope, cancellationToken);
        if (!long.TryParse(revision, NumberStyles.None, CultureInfo.InvariantCulture, out var expected) || expected < 0)
            throw InvalidColumnMutation("A collection revision is required.");
        if (current != expected)
            throw new CollectionPageException("paging_collection_changed", "The board changed. Refresh before changing columns.");
        var column = await mutation(db);
        var next = await ReadColumnRevisionAsync(db, scope, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(column, next.ToString(CultureInfo.InvariantCulture));
    }

    private static async Task<long> ReadColumnRevisionAsync(KanbanDbContext db, string scope, CancellationToken cancellationToken) =>
        await db.CollectionRevisions.Where(row => row.Scope == scope).Select(row => (long?)row.Revision)
            .SingleOrDefaultAsync(cancellationToken)
        ?? throw new CollectionPageException("paging_unavailable", "Collection revision is unavailable.");

    private static async Task<ColumnEntity> RequireMutationColumnAsync(KanbanDbContext db, int boardId, int columnId,
        CancellationToken cancellationToken) => await db.Columns.SingleOrDefaultAsync(
            row => row.Id == columnId && row.BoardId == boardId, cancellationToken)
        ?? throw new WorkspaceException(WorkspaceException.NotFound, "The column was not found.");

    private static async Task<string> UniqueColumnNameAsync(KanbanDbContext db, int boardId, int columnId,
        string requested, CancellationToken cancellationToken)
    {
        return await ColumnNameQueries.FindAvailableAsync(db, boardId, columnId, requested, cancellationToken)
            ?? throw InvalidColumnMutation("Choose a more specific column name.");
    }

    private static ColumnDto ToMutationColumn(ColumnEntity column) => new()
    {
        Id = column.Id, BoardId = column.BoardId, ColumnName = column.ColumnName, Position = column.Position,
        MaxTaskLimit = column.MaxTaskLimit, Width = column.Width, ColorHex = column.ColorHex,
        IsArchive = column.IsArchive, IsCompleted = column.IsCompleted, IsFuture = column.IsFuture
    };

    private static CollectionPageException InvalidColumnMutation(string message) => new("paging_request_invalid", message);
}
