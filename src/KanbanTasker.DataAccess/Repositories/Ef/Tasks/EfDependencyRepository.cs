using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfDependencyRepository(IDbContextFactory<KanbanDbContext> dbContextFactory) : IDependencyRepository
{
    public bool Exists(int blockingTaskId, int blockedTaskId)
    {
        using var db = dbContextFactory.CreateDbContext();
        return db.Dependencies.Any(item => item.BlockingTaskId == blockingTaskId && item.BlockedTaskId == blockedTaskId);
    }

    public TaskDependencyDto Add(TaskDependencyDto dependency)
    {
        using var db = dbContextFactory.CreateDbContext();
        var entity = dependency.ToEntity();
        db.Dependencies.Add(entity);
        db.SaveChanges();
        return entity.ToDto();
    }

    public bool Delete(int id)
    {
        using var db = dbContextFactory.CreateDbContext();
        var entity = db.Dependencies.SingleOrDefault(item => item.Id == id);
        if (entity == null)
        {
            return false;
        }

        db.Dependencies.Remove(entity);
        db.SaveChanges();
        return true;
    }

    public List<TaskDependencyDto> GetByTask(int taskId)
    {
        using var db = dbContextFactory.CreateDbContext();
        return db.Dependencies.AsNoTracking()
            .Where(dependency => dependency.BlockingTaskId == taskId || dependency.BlockedTaskId == taskId)
            .AsEnumerable()
            .Select(dependency => dependency.ToDto())
            .ToList();
    }
}
