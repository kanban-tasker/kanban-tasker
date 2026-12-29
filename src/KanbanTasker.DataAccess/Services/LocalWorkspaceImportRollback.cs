using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Services;

/// <summary>Removes only the new workspace graphs recorded by an interrupted local import.</summary>
public static class LocalWorkspaceImportRollback
{
    public static async Task RemoveAsync(IDbContextFactory<KanbanDbContext> factory,
        IReadOnlyCollection<int> workspaceIds, CancellationToken cancellationToken)
    {
        if (workspaceIds.Count == 0) return;
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var taskIds = db.Tasks.Where(task => task.Board != null && task.Board.WorkspaceId != null
                && workspaceIds.Contains(task.Board.WorkspaceId.Value))
            .Select(task => task.Id);
        await db.Dependencies.Where(dependency => taskIds.Contains(dependency.BlockingTaskId)
            || taskIds.Contains(dependency.BlockedTaskId)).ExecuteDeleteAsync(cancellationToken);
        // Workspace attachment references deliberately restrict deletion; remove
        // attempt-owned rows before deleting their parent graph. Files are handled
        // by the caller from its durable, explicit path inventory.
        await db.Attachments.Where(attachment => workspaceIds.Contains(attachment.WorkspaceId))
            .ExecuteDeleteAsync(cancellationToken);
        var boardIds = db.Boards.Where(board => board.WorkspaceId != null && workspaceIds.Contains(board.WorkspaceId.Value))
            .Select(board => board.Id);
        // Columns have no cascading board relationship in the supported local schema.
        await db.Columns.Where(column => boardIds.Contains(column.BoardId)).ExecuteDeleteAsync(cancellationToken);
        await db.Workspaces.Where(workspace => workspaceIds.Contains(workspace.Id))
            .ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
