using System.Globalization;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

public sealed record TaskMoveGroup(string Key, string DefaultName, string Category, EffectiveTaskColumn? EffectiveColumn = null);

/// <summary>Resolves an authorized board's displayed group while its workspace mutation lock is held.</summary>
public static class TaskMoveGroupQueries
{
    /// <summary>Capture after saving and before committing, while the workspace mutation lock is still held.</summary>
    public static async Task<string> ReadCommittedRevisionAsync(KanbanDbContext db, int workspaceId,
        CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A move revision requires an active workspace mutation transaction.");
        var scope = $"workspace:{workspaceId}";
        var revision = await db.CollectionRevisions.AsNoTracking().Where(row => row.Scope == scope)
            .Select(row => (long?)row.Revision).SingleOrDefaultAsync(cancellationToken)
            ?? throw new CollectionPageException("paging_revision_unavailable", "The collection version is unavailable.");
        return revision.ToString(CultureInfo.InvariantCulture);
    }

    public static async Task<TaskMoveGroup?> ResolveAsync(KanbanDbContext db, int workspaceId, int boardId,
        MoveTaskRequestDto request, CancellationToken cancellationToken)
    {
        if (request.EffectiveColumnId.HasValue)
            return await ResolveEffectiveAsync(db, workspaceId, boardId, request, cancellationToken);
        if (request.ColumnGroup is null && request.CollectionVersion is null) return null;
        if (string.IsNullOrWhiteSpace(request.ColumnGroup) || request.ColumnGroup.Length > 200
            || string.IsNullOrWhiteSpace(request.Category) || request.Category.Length > 200
            || !long.TryParse(request.CollectionVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var expected) || expected < 0)
            throw new CollectionPageException("paging_request_invalid", "A board group and its collection revision are required.");

        var scope = $"workspace:{workspaceId}";
        var revision = await db.CollectionRevisions.Where(row => row.Scope == scope)
            .Select(row => (long?)row.Revision).SingleOrDefaultAsync(cancellationToken);
        if (revision != expected)
            throw new CollectionPageException("paging_collection_changed", "The board changed. Refresh it before moving a task.");

        var columns = db.Columns.Where(column => column.BoardId == boardId);
        var defaultName = await columns.Where(column => !string.IsNullOrWhiteSpace(column.ColumnName))
            .OrderBy(column => column.Position).ThenBy(column => column.Id).Select(column => column.ColumnName)
            .FirstOrDefaultAsync(cancellationToken) ?? "Open";
        var collation = PagingTextFunctions.Collation(db);
        // Discovery folds stored labels verbatim; historical whitespace is part of its advertised key.
        var category = request.Category;
        var normalized = await db.Boards.Where(board => board.Id == boardId)
            .Select(_ => PagingTextFunctions.Fold(category)).SingleAsync(cancellationToken);
        if (!string.Equals(normalized, request.ColumnGroup, StringComparison.Ordinal))
            throw new CollectionPageException("paging_request_invalid", "The destination does not match the board group.");

        var configured = await columns.Where(column => EF.Functions.Collate(PagingTextFunctions.Fold(
                string.IsNullOrWhiteSpace(column.ColumnName) ? defaultName : column.ColumnName), collation) == request.ColumnGroup)
            .OrderBy(column => column.Position).ThenBy(column => column.Id)
            .Select(column => string.IsNullOrWhiteSpace(column.ColumnName) ? defaultName : column.ColumnName)
            .FirstOrDefaultAsync(cancellationToken);
        if (configured is not null) return new(request.ColumnGroup, defaultName, configured);

        var historical = await db.Tasks.Where(task => task.BoardId == boardId && !task.IsArchived
                && EF.Functions.Collate(PagingTextFunctions.Fold(
                    string.IsNullOrWhiteSpace(task.Category) ? defaultName : task.Category), collation) == request.ColumnGroup)
            .OrderBy(task => task.Id).Select(task => string.IsNullOrWhiteSpace(task.Category) ? defaultName : task.Category)
            .FirstOrDefaultAsync(cancellationToken);
        return historical is not null ? new(request.ColumnGroup, defaultName, historical)
            : throw new CollectionPageException("paging_collection_changed", "The destination group no longer exists.");
    }

    private static async Task<TaskMoveGroup> ResolveEffectiveAsync(KanbanDbContext db, int workspaceId, int boardId,
        MoveTaskRequestDto request, CancellationToken cancellationToken)
    {
        if (request.EffectiveColumnId is not > 0 || request.ColumnGroup is not null || request.Category is null
            || request.Category.Length > 200 || !long.TryParse(request.CollectionVersion, NumberStyles.None,
                CultureInfo.InvariantCulture, out var expected) || expected < 0)
            throw new CollectionPageException("paging_request_invalid", "A configured column and its collection revision are required.");
        var scope = $"workspace:{workspaceId}";
        var revision = await db.CollectionRevisions.Where(row => row.Scope == scope)
            .Select(row => (long?)row.Revision).SingleOrDefaultAsync(cancellationToken);
        if (revision != expected)
            throw new CollectionPageException("paging_collection_changed", "The board changed. Refresh it before moving a task.");
        var selected = await EffectiveTaskColumnQueries.ResolveAsync(db, workspaceId, boardId,
            request.EffectiveColumnId.Value, cancellationToken);
        if (!string.Equals(request.Category, selected.Name, StringComparison.Ordinal))
            throw new CollectionPageException("paging_request_invalid", "The destination does not match the configured column.");
        return new(string.Empty, string.Empty, selected.Name, selected);
    }
}
