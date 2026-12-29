using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfTaskActivityRepository(IDbContextFactory<KanbanDbContext> dbContextFactory) : ITaskActivityRepository
{
    public TaskActivityEntryDto Add(TaskActivityEntryDto entry)
    {
        using var db = dbContextFactory.CreateDbContext();
        var entity = entry.ToEntity();
        entity.Body = NormalizeBody(entry.Body);
        entity.AuthorDisplayName = NormalizeAuthorDisplayName(entry.AuthorDisplayName);
        entity.CreatedAt = entry.CreatedAt == default ? DateTimeOffset.Now : entry.CreatedAt;
        db.TaskActivityEntries.Add(entity);
        db.SaveChanges();
        return entity.ToDto();
    }

    public bool Update(TaskActivityEntryDto entry)
    {
        using var db = dbContextFactory.CreateDbContext();
        var entity = db.TaskActivityEntries.SingleOrDefault(item => item.Id == entry.Id && item.TaskId == entry.TaskId && item.DeletedAt == null);
        if (entity == null)
        {
            return false;
        }

        entity.Body = NormalizeBody(entry.Body);
        entity.UpdatedAt = DateTimeOffset.Now;
        db.SaveChanges();
        return true;
    }

    public bool Delete(int id)
    {
        using var db = dbContextFactory.CreateDbContext();
        var entity = db.TaskActivityEntries.SingleOrDefault(item => item.Id == id && item.DeletedAt == null);
        if (entity == null)
        {
            return false;
        }

        entity.Body = string.Empty;
        entity.DeletedAt = DateTimeOffset.Now;
        entity.UpdatedAt = entity.DeletedAt;
        db.SaveChanges();
        return true;
    }

    public List<TaskActivityEntryDto> GetByTask(int taskId)
    {
        using var db = dbContextFactory.CreateDbContext();
        var entries = db.TaskActivityEntries.AsNoTracking()
            .Where(activity => activity.TaskId == taskId && activity.DeletedAt == null)
            .ToList();

        return entries
            .OrderByDescending(activity => activity.CreatedAt)
            .ThenByDescending(activity => activity.Id)
            .Select(activity => activity.ToDto())
            .ToList();
    }

    private static string NormalizeBody(string body)
    {
        var trimmed = body.Trim();
        if (trimmed.Length is 0 or > 4000)
        {
            throw new ArgumentException("Activity body must be between 1 and 4000 characters.", nameof(body));
        }

        return trimmed;
    }

    private static string NormalizeAuthorDisplayName(string authorDisplayName) =>
        string.IsNullOrWhiteSpace(authorDisplayName) ? "You" : authorDisplayName.Trim();
}
