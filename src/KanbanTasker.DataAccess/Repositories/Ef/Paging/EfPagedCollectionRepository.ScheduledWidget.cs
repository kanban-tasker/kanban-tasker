using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    private Task<CollectionPageResult<AgendaTaskDto>> ReadScheduledWidgetTasksAsync(
        CollectionPageRead read,
        AgendaQuery query,
        CancellationToken token) => ReadAsync(read, async db =>
        {
            var candidates = ScheduledWidgetCandidates(db, read, query);

            var count = read.After is null ? await candidates.LongCountAsync(token) : (long?)null;
            var collation = PagingTextCollation(db);

            var rows = candidates.Select(DashboardTaskProjection).Select(task => new AgendaPageRow
            {
                Task = task,
                DueTicks = TaskDueSortFunctions.SortTicks(task.StartAt ?? task.DueAt, task.StartAt ?? task.DueAt, null, "UTC")
                    ?? long.MaxValue,
                Rank = EF.Functions.Collate(PagingTextFunctions.Fold(task.ColorKey) + "#", collation) == "HIGH#" ? 0 :
                    EF.Functions.Collate(PagingTextFunctions.Fold(task.ColorKey) + "#", collation) == "MEDIUM#" ? 1 :
                    EF.Functions.Collate(PagingTextFunctions.Fold(task.ColorKey) + "#", collation) == "LOW#" ? 2 : 3,
                TitleOrder = EF.Functions.Collate(PagingTextFunctions.Fold(task.Title), collation),
                WorkspaceOrder = string.Empty
            });

            return await ReadWidgetAgendaPageAsync(rows, read, query.AnchorTaskId, query.BeforeTaskId, count, token);
        }, token, includeWorkspaceRevisions: true);

    private static IQueryable<TaskEntity> ScheduledWidgetCandidates(
        KanbanDbContext db,
        CollectionPageRead read,
        AgendaQuery query)
    {
        var workspaceIds = db.WorkspaceMembers.Where(member => member.UserProfileId == read.AccountId &&
            member.Workspace != null && member.Workspace.ArchivedAt == null && member.Workspace.DeletionToken == null)
            .Select(member => member.WorkspaceId);

        if (read.WorkspaceId != 0)
        {
            workspaceIds = workspaceIds.Where(id => id == read.WorkspaceId);
        }

        var tasks = db.Tasks.AsNoTracking().Where(task => !task.IsArchived && task.Board != null &&
                    task.Board.WorkspaceId.HasValue && workspaceIds.Contains(task.Board.WorkspaceId.Value));

        if (query.Scope == AgendaScope.All)
        {
            tasks = tasks.Where(task => task.Board!.ArchivedAt == null);
            tasks = ScheduledWidgetAllCandidates(tasks, query);
        }

        return tasks.Where(task => task.FinishedAt == null && (task.StartAt != null || task.DueAt != null));
    }

    private static IQueryable<TaskEntity> ScheduledWidgetAllCandidates(IQueryable<TaskEntity> tasks, AgendaQuery query)
    {
        var nextDay = query.To!.Value.UtcTicks;
        var weekEnd = query.From!.Value.AddDays(7).UtcTicks;
        // The original top-eight upcoming preview consumes completed rows before widget eligibility is applied.
        var dated = DashboardDates(tasks, query.From.Value);
        var upcomingIds = dated.Where(row => row.Boundary >= nextDay && row.Boundary <= weekEnd)
            .OrderBy(row => row.Due).ThenBy(row => row.Task.Board!.Name).ThenBy(row => row.Task.Id)
            .Take(8).Select(row => row.Task.Id);

        return dated.Where(row => row.Boundary < nextDay || upcomingIds.Contains(row.Task.Id)).Select(row => row.Task);
    }
}
