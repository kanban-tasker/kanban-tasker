using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfTaskRepository(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IWorkspaceContext workspaceContext) : ITaskRepository
{
    internal EfTaskRepository ForWorkspace(IWorkspaceContext capturedWorkspace) =>
        new(dbContextFactory, capturedWorkspace);

    public List<TaskDto> GetAll(bool includeDetails)
    {
        using var db = dbContextFactory.CreateDbContext();
        using var snapshot = includeDetails ? TaskGraphReads.BeginRead(db) : null;
        return QueryTasks(db, includeDetails)
            .OrderBy(task => task.BoardId)
            .ThenBy(task => task.Category)
            .ThenBy(task => task.PositionKey)
            .ThenBy(task => task.Id)
            .AsEnumerable()
            .Select(task => task.ToDto())
            .ToList();
    }

    public List<TaskDto> Search(TaskSearchOptions options, bool includeDetails)
    {
        using var db = dbContextFactory.CreateDbContext();
        using var snapshot = includeDetails ? TaskGraphReads.BeginRead(db) : null;
        var query = QueryTasks(db, includeDetails);

        if (!options.IncludeArchived)
        {
            query = query.Where(task => !task.IsArchived);
        }

        if (options.BoardId is > 0)
        {
            query = query.Where(task => task.BoardId == options.BoardId);
        }

        if (!string.IsNullOrWhiteSpace(options.Column))
        {
            query = query.Where(task => task.Category == options.Column);
        }

        if (!string.IsNullOrWhiteSpace(options.Priority))
        {
            query = query.Where(task => task.ColorKey == options.Priority);
        }

        if (!string.IsNullOrWhiteSpace(options.Query))
        {
            var scope = query;
            var needle = options.Query.Trim();
            query = query.Where(task =>
                task.Title.Contains(needle) ||
                task.Description.Contains(needle) ||
                task.Tags.Contains(needle) ||
                task.Category.Contains(needle) ||
                (task.Board != null && task.Board.Name.Contains(needle)) ||
                task.Attachments.Any(attachment => attachment.FileName.Contains(needle)) ||
                task.Steps.Any(step => step.Title.Contains(needle)) ||
                task.NoteVersions.Any(note => note.Content.Contains(needle)));

            if (snapshot is not null && db.Database.IsSqlite())
            {
                // Search once per snapshot. Pass all matching IDs as one SQLite JSON parameter
                // so each collection read avoids rescanning the text and related records.
                var ids = query.Select(task => task.Id).ToArray();
                if (ids.Length == 0) return [];
                query = scope.Where(task => EF.Parameter(ids).Contains(task.Id));
            }
        }

        if (!db.Database.IsSqlite())
        {
            query = ApplyDueAtRange(query, options.From, options.To);
        }

        var orderedTasks = query
            .OrderBy(task => task.BoardId)
            .ThenBy(task => task.Category)
            .ThenBy(task => task.PositionKey)
            .ThenBy(task => task.Id)
            .AsEnumerable();

        if (db.Database.IsSqlite() && DateTimeOffsetRange.HasBounds(options.From, options.To))
        {
            orderedTasks = orderedTasks.Where(task =>
                DateTimeOffsetRange.ContainsNullable(task.DueAt, options.From, options.To));
        }

        return orderedTasks.Select(task => task.ToDto()).ToList();
    }

    public TaskDto? Get(int id, bool includeDetails)
    {
        using var db = dbContextFactory.CreateDbContext();
        using var snapshot = includeDetails ? TaskGraphReads.BeginRead(db) : null;
        return QueryTasks(db, includeDetails).SingleOrDefault(task => task.Id == id)?.ToDto();
    }

    public TaskDto Add(TaskDto task)
    {
        using var db = dbContextFactory.CreateDbContext();
        var entity = task.ToEntity();
        db.Tasks.Add(entity);
        db.SaveChanges();
        return entity.ToDto();
    }

    public bool Update(TaskDto task)
    {
        using var db = dbContextFactory.CreateDbContext();
        var workspaceId = workspaceContext.CurrentWorkspaceId;
        var entity = db.Tasks.Include(item => item.Board)
            .SingleOrDefault(item => item.Id == task.Id && item.Board != null && item.Board.WorkspaceId == workspaceId);
        if (entity == null)
        {
            return false;
        }

        entity.Apply(task);
        db.SaveChanges();
        return true;
    }

    public bool Delete(int id)
    {
        using var db = dbContextFactory.CreateDbContext();
        var workspaceId = workspaceContext.CurrentWorkspaceId;
        var entity = db.Tasks.Include(item => item.Board)
            .SingleOrDefault(item => item.Id == id && item.Board != null && item.Board.WorkspaceId == workspaceId);
        if (entity == null)
        {
            return false;
        }

        db.Tasks.Remove(entity);
        db.SaveChanges();
        return true;
    }

    public int CountActiveInColumn(int boardId, string category)
    {
        using var db = dbContextFactory.CreateDbContext();
        return db.Tasks.Count(item => item.BoardId == boardId && item.Category == category && !item.IsArchived);
    }

    public long GetNextPositionKey(int boardId, string category)
    {
        using var db = dbContextFactory.CreateDbContext();
        var lastPosition = db.Tasks
            .Where(item => item.BoardId == boardId && item.Category == category && !item.IsArchived)
            .OrderByDescending(item => item.PositionKey)
            .Select(item => (long?)item.PositionKey)
            .FirstOrDefault();
        return (lastPosition ?? 0L) + TaskOrdering.PositionKeyStep;
    }

    public int DeleteByColumn(int boardId, string category)
    {
        using var db = dbContextFactory.CreateDbContext();
        var tasks = db.Tasks.Where(task => task.BoardId == boardId && task.Category == category).ToList();
        db.Tasks.RemoveRange(tasks);
        db.SaveChanges();
        return tasks.Count;
    }

    public void UpdateColumnData(int id, string category, long positionKey)
    {
        using var db = dbContextFactory.CreateDbContext();
        var workspaceId = workspaceContext.CurrentWorkspaceId;
        var entity = db.Tasks.Include(item => item.Board)
            .SingleOrDefault(item => item.Id == id && item.Board != null && item.Board.WorkspaceId == workspaceId);
        if (entity == null)
        {
            return;
        }

        entity.Category = category;
        entity.PositionKey = positionKey;
        db.SaveChanges();
    }

    public void UpdatePositionKey(int id, long positionKey)
    {
        using var db = dbContextFactory.CreateDbContext();
        var workspaceId = workspaceContext.CurrentWorkspaceId;
        var entity = db.Tasks.Include(item => item.Board)
            .SingleOrDefault(item => item.Id == id && item.Board != null && item.Board.WorkspaceId == workspaceId);
        if (entity == null)
        {
            return;
        }

        entity.PositionKey = positionKey;
        db.SaveChanges();
    }

    public void UpdateColumnName(int id, string category)
    {
        using var db = dbContextFactory.CreateDbContext();
        var workspaceId = workspaceContext.CurrentWorkspaceId;
        var entity = db.Tasks.Include(item => item.Board)
            .SingleOrDefault(item => item.Id == id && item.Board != null && item.Board.WorkspaceId == workspaceId);
        if (entity == null)
        {
            return;
        }

        entity.Category = category;
        db.SaveChanges();
    }

    private IQueryable<Entities.TaskEntity> QueryTasks(KanbanDbContext db, bool includeDetails)
    {
        var workspaceId = workspaceContext.CurrentWorkspaceId;
        var query = db.Tasks.AsNoTracking()
            .Where(task => task.Board != null && task.Board.WorkspaceId == workspaceId);
        if (includeDetails)
        {
            query = TaskGraphReads.ApplyReadMode(db, query)
                .Include(task => task.Board)
                .Include(task => task.Attachments)
                .Include(task => task.Steps)
                .Include(task => task.NoteVersions)
                .Include(task => task.BlockingDependencies)
                .Include(task => task.BlockedByDependencies);
        }

        return query;
    }

    private static IQueryable<Entities.TaskEntity> ApplyDueAtRange(
        IQueryable<Entities.TaskEntity> query,
        DateTimeOffset? from,
        DateTimeOffset? to)
    {
        if (from.HasValue)
        {
            var lowerBound = from.Value.ToUniversalTime();
            query = query.Where(task => task.DueAt == null || task.DueAt >= lowerBound);
        }

        if (to.HasValue)
        {
            var upperBound = to.Value.ToUniversalTime();
            query = query.Where(task => task.DueAt == null || task.DueAt <= upperBound);
        }

        return query;
    }
}
