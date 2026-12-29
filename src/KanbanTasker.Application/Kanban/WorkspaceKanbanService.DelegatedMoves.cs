using System.Diagnostics;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Application.Kanban;

public sealed partial class WorkspaceKanbanService
{
    private async Task<PersistedTask> PersistDelegatedMoveAsync(KanbanDbContext db, WorkspaceSession session,
        WorkspaceQuotaMutation transaction, TaskDto requested, MoveDelegatedTask command, CancellationToken cancellationToken)
    {
        var timing = Stopwatch.StartNew();
        if (!await db.Boards.AnyAsync(board => board.Id == requested.BoardId &&
            board.WorkspaceId == session.WorkspaceId && board.ArchivedAt == null, cancellationToken))
        {
            throw new DelegatedAccessDeniedException();
        }

        var column = await TaskColumnSaveQueries.FindNameAsync(db, session.WorkspaceId,
            requested.BoardId, requested.Category, cancellationToken) ?? throw new DelegatedRequestException();
        var task = await db.Tasks.SingleAsync(item => item.Id == requested.Id, cancellationToken);
        if (task.BoardId != requested.BoardId)
        {
            // Cross-board relocation already uses the full-save path. Retain its
            // quota/reminder behavior before applying the existing neighbor ordering.
            await PersistTaskAsync(db, session, transaction, requested, cancellationToken);
        }

        var moved = await PersistMoveAsync(db, session, task, column, new MoveTaskRequestDto
        {
            Category = column,
            BeforeTaskId = command.BeforeTaskId,
            AfterTaskId = command.AfterTaskId,
            ClientMoveId = command.OperationKey
        }, group: null, cancellationToken);

        return new PersistedTask(moved.Task, timing.ElapsedMilliseconds, 0, 0);
    }
}
