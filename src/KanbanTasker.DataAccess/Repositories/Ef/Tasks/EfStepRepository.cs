using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfStepRepository(IDbContextFactory<KanbanDbContext> dbContextFactory) : IStepRepository
{
    public TaskStepDto? SetCompletion(int workspaceId, int taskId, int stepId, bool isComplete)
    {
        using var db = dbContextFactory.CreateDbContext();
        using var transaction = db.Database.BeginTransaction();
        var query = db.Steps.Where(step => step.Id == stepId && step.TaskId == taskId
            && step.Task!.Board!.WorkspaceId == workspaceId);
        var now = DateTimeOffset.UtcNow;
        // Update only completion columns, including when another window renamed or moved the step.
        var affected = query.ExecuteUpdate(setters => setters
            .SetProperty(step => step.CompletedAt, step => isComplete
                ? (step.IsComplete ? step.CompletedAt : now) : (DateTimeOffset?)null)
            .SetProperty(step => step.IsComplete, isComplete));
        var receipt = affected == 0 ? null : query.AsNoTracking().Single().ToDto();
        transaction.Commit();
        return receipt;
    }

    public TaskStepDto Add(TaskStepDto step)
    {
        using var db = dbContextFactory.CreateDbContext();
        var entity = step.ToEntity();
        db.Steps.Add(entity);
        db.SaveChanges();
        return entity.ToDto();
    }

    public bool Update(TaskStepDto step)
    {
        using var db = dbContextFactory.CreateDbContext();
        var entity = db.Steps.SingleOrDefault(item => item.Id == step.Id);
        if (entity == null)
        {
            return false;
        }

        entity.Title = step.Title;
        entity.IsComplete = step.IsComplete;
        entity.CompletedAt = step.CompletedAt;
        entity.Position = step.Position;
        db.SaveChanges();
        return true;
    }

    public bool Delete(int id, out int taskId)
    {
        using var db = dbContextFactory.CreateDbContext();
        var entity = db.Steps.SingleOrDefault(item => item.Id == id);
        taskId = entity?.TaskId ?? 0;
        if (entity == null)
        {
            return false;
        }

        db.Steps.Remove(entity);
        db.SaveChanges();
        return true;
    }

    public List<TaskStepDto> GetByTask(int taskId)
    {
        using var db = dbContextFactory.CreateDbContext();
        return db.Steps.AsNoTracking()
            .Where(step => step.TaskId == taskId)
            .OrderBy(step => step.Position)
            .AsEnumerable()
            .Select(step => step.ToDto())
            .ToList();
    }

    public int CountByTask(int taskId)
    {
        using var db = dbContextFactory.CreateDbContext();
        return db.Steps.Count(item => item.TaskId == taskId);
    }

    public void Reindex(int taskId)
    {
        using var db = dbContextFactory.CreateDbContext();
        var steps = db.Steps.Where(step => step.TaskId == taskId).OrderBy(step => step.Position).ToList();
        for (var i = 0; i < steps.Count; i++)
        {
            steps[i].Position = i;
        }

        db.SaveChanges();
    }
}
