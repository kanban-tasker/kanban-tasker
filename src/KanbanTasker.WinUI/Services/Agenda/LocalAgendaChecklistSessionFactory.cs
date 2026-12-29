using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Services;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.WinUI.Services.Agenda;

/// <summary>Local agenda infrastructure uses the same captured SQLite scope as LocalAgendaService.</summary>
public sealed class LocalAgendaChecklistSessionFactory(IDbContextFactory<KanbanDbContext> database, EfTaskServices tasks)
{
    public IAgendaChecklistSession Capture(string identity, int workspaceId, int taskId, Func<bool> current) =>
        new Session(identity, workspaceId, taskId, current, database, tasks);

    private sealed record Position(int Id, long Order, string Version);
    private sealed class Session(string identity, int workspaceId, int taskId, Func<bool> current,
        IDbContextFactory<KanbanDbContext> database, EfTaskServices tasks) : IAgendaChecklistSession
    {
        public string Identity => identity;
        public int WorkspaceId => workspaceId;
        public int TaskId => taskId;
        public bool IsCurrent => current();
        private void Verify()
        {
            if (!IsCurrent || workspaceId <= 0 || taskId <= 0) throw new OperationCanceledException("The local agenda owner changed.");
        }
        private IQueryable<TaskStepEntity> Steps(KanbanDbContext db) => db.Steps.AsNoTracking()
            .Where(step => step.TaskId == taskId && step.Task!.Board!.WorkspaceId == workspaceId);

        public async Task<PageDto<TaskStepDto>> ReadAsync(TaskWindowRead seek, int pageSize, CancellationToken cancellationToken)
        {
            Verify();
            if (pageSize is < 1 or > 50) throw new ArgumentOutOfRangeException(nameof(pageSize));
            await using var db = await database.CreateDbContextAsync(cancellationToken);
            await using var snapshot = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken);
            if (!await db.Tasks.AnyAsync(task => task.Id == taskId && task.Board!.WorkspaceId == workspaceId, cancellationToken))
                throw new InvalidOperationException("The task no longer exists in this workspace.");
            var query = Steps(db);
            var total = await query.LongCountAsync(cancellationToken);
            var completed = await query.LongCountAsync(step => step.IsComplete, cancellationToken);
            var revision = await db.CollectionRevisions.Where(row => row.Scope == $"workspace:{workspaceId}")
                .Select(row => row.Revision).SingleAsync(cancellationToken);
            var version = $"{revision}:{total}:{completed}";
            Position? position = seek.Cursor is null ? null : JsonSerializer.Deserialize<Position>(seek.Cursor);
            if (position is not null && position.Version != version) throw new InvalidOperationException("The checklist changed. Refresh steps.");
            var backward = seek.BeforeTaskId.HasValue;
            if (position is null && (seek.AnchorTaskId ?? seek.BeforeTaskId) is int anchorId)
            {
                var anchor = await query.Where(step => step.Id == anchorId).SingleOrDefaultAsync(cancellationToken)
                    ?? throw new InvalidOperationException("The checklist position changed. Refresh steps.");
                position = new(anchor.Id, anchor.Position, version);
            }
            var inclusive = seek.Cursor is null && seek.AnchorTaskId.HasValue;
            if (position is { } cursor)
                query = backward ? query.Where(step => step.Position < cursor.Order || step.Position == cursor.Order && step.Id < cursor.Id)
                    : query.Where(step => step.Position > cursor.Order || step.Position == cursor.Order && (step.Id > cursor.Id || inclusive && step.Id == cursor.Id));
            var ordered = backward ? query.OrderByDescending(step => step.Position).ThenByDescending(step => step.Id)
                : query.OrderBy(step => step.Position).ThenBy(step => step.Id);
            var rows = await ordered.Take(pageSize + 1).ToListAsync(cancellationToken);
            var retained = rows.Take(pageSize).ToArray();
            var next = rows.Count > pageSize && retained.Length > 0
                ? JsonSerializer.Serialize(new Position(retained[^1].Id, retained[^1].Position, version)) : null;
            if (backward) Array.Reverse(retained);
            Verify();
            await snapshot.CommitAsync(cancellationToken);
            return new(retained.Select(step => step.ToDto()).ToArray(), next, version, total,
                IsAnchoredWindow: seek.AnchorTaskId.HasValue || backward, StepCounts: new(completed));
        }
        public async Task<TaskStepDto> ReadOwnedStepAsync(int stepId)
        {
            Verify();
            await using var db = await database.CreateDbContextAsync();
            var step = await Steps(db).SingleOrDefaultAsync(row => row.Id == stepId)
                ?? throw new InvalidOperationException("The step no longer exists in this workspace.");
            Verify();
            return step.ToDto();
        }
        public async Task<TaskStepDto> SaveAsync(TaskStepDto step)
        {
            Verify();
            if (step.TaskId != taskId || step.Id <= 0) throw new InvalidOperationException("Invalid checklist owner.");
            var service = tasks.ForWorkspace(workspaceId);
            Verify();
            var result = await Task.Run(() => service.SetStepCompletion(taskId, step.Id, step.IsComplete));
            if (!result.Success) throw new AgendaStepRejectedException(result.ErrorMessage ?? "Step could not be saved.");
            return result.Entity;
        }
    }
}
