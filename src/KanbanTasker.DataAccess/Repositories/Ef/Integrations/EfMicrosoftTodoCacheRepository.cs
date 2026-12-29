using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfMicrosoftTodoCacheRepository(IDbContextFactory<KanbanDbContext> dbContextFactory) : IMicrosoftTodoCacheRepository
{
    public List<MicrosoftTodoListCacheDto> GetLists(string? accountName = null, int? userProfileId = null)
    {
        using var db = dbContextFactory.CreateDbContext();
        var query = ApplyScope(db.MicrosoftTodoLists.AsNoTracking(), accountName, userProfileId);

        return query.OrderBy(list => list.DisplayName).Select(list => list.ToDto()).ToList();
    }

    public List<MicrosoftTodoTaskCacheDto> GetTasks(string? accountName = null, int? userProfileId = null)
    {
        using var db = dbContextFactory.CreateDbContext();
        var query = ApplyScope(db.MicrosoftTodoTasks.AsNoTracking(), accountName, userProfileId);

        return query
            .AsEnumerable()
            .OrderBy(task => task.DueAt ?? DateTimeOffset.MaxValue)
            .ThenBy(task => task.Title)
            .Select(task => task.ToDto())
            .ToList();
    }

    public void ReplaceLists(string accountName, IEnumerable<MicrosoftTodoListCacheDto> lists, int? userProfileId = null)
    {
        EnsureWriteScope(accountName, userProfileId);
        using var db = dbContextFactory.CreateDbContext();
        var existing = ApplyScope(db.MicrosoftTodoLists, accountName, userProfileId).ToList();
        db.MicrosoftTodoLists.RemoveRange(existing);
        db.MicrosoftTodoLists.AddRange(lists.Select(list => list.ToEntity(accountName, userProfileId)));
        db.SaveChanges();
    }

    public void ReplaceTasks(string accountName, IEnumerable<MicrosoftTodoTaskCacheDto> tasks, int? userProfileId = null)
    {
        EnsureWriteScope(accountName, userProfileId);
        using var db = dbContextFactory.CreateDbContext();
        var existing = ApplyScope(db.MicrosoftTodoTasks, accountName, userProfileId).ToList();
        db.MicrosoftTodoTasks.RemoveRange(existing);
        db.MicrosoftTodoTasks.AddRange(tasks.Select(task => task.ToEntity(accountName, task.ExternalListId, userProfileId)));
        db.SaveChanges();
    }

    public void ReplaceTasksForList(string accountName, string externalListId, IEnumerable<MicrosoftTodoTaskCacheDto> tasks, int? userProfileId = null)
    {
        EnsureWriteScope(accountName, userProfileId);
        using var db = dbContextFactory.CreateDbContext();
        var existing = ApplyScope(db.MicrosoftTodoTasks, accountName, userProfileId)
            .Where(task => task.ExternalListId == externalListId)
            .ToList();
        db.MicrosoftTodoTasks.RemoveRange(existing);
        db.MicrosoftTodoTasks.AddRange(tasks.Select(task => task.ToEntity(accountName, externalListId, userProfileId)));
        db.SaveChanges();
    }

    public MicrosoftTodoTaskCacheDto UpsertTask(string accountName, MicrosoftTodoTaskCacheDto task, int? userProfileId = null)
    {
        EnsureWriteScope(accountName, userProfileId);
        using var db = dbContextFactory.CreateDbContext();
        var entity = ApplyScope(db.MicrosoftTodoTasks, accountName, userProfileId)
            .SingleOrDefault(existing =>
                existing.ExternalListId == task.ExternalListId &&
                existing.ExternalTaskId == task.ExternalTaskId);

        if (entity == null)
        {
            entity = task.ToEntity(accountName, task.ExternalListId, userProfileId);
            db.MicrosoftTodoTasks.Add(entity);
        }
        else
        {
            entity.UserProfileId = userProfileId ?? entity.UserProfileId;
            entity.ExternalListName = task.ExternalListName;
            entity.ETag = task.ETag;
            entity.Title = task.Title;
            entity.Body = task.Body;
            entity.Importance = task.Importance;
            entity.Status = task.Status;
            entity.Categories = task.Categories;
            entity.CreatedAt = task.CreatedAt;
            entity.LastModifiedAt = task.LastModifiedAt;
            entity.StartAt = task.StartAt;
            entity.DueAt = task.DueAt;
            entity.ReminderAt = task.ReminderAt;
            entity.IsReminderOn = task.IsReminderOn;
            entity.ChecklistCount = task.ChecklistCount;
            entity.CompletedChecklistCount = task.CompletedChecklistCount;
            entity.LastRefreshedAt = task.LastRefreshedAt == default ? DateTimeOffset.Now : task.LastRefreshedAt;
        }

        db.SaveChanges();
        return entity.ToDto();
    }

    public void Clear(string? accountName = null, int? userProfileId = null)
    {
        using var db = dbContextFactory.CreateDbContext();
        var lists = ApplyScope(db.MicrosoftTodoLists, accountName, userProfileId);
        var tasks = ApplyScope(db.MicrosoftTodoTasks, accountName, userProfileId);

        db.MicrosoftTodoLists.RemoveRange(lists.ToList());
        db.MicrosoftTodoTasks.RemoveRange(tasks.ToList());
        db.SaveChanges();
    }

    private static IQueryable<MicrosoftTodoListCacheEntity> ApplyScope(
        IQueryable<MicrosoftTodoListCacheEntity> query,
        string? accountName,
        int? userProfileId)
    {
        if (!HasScope(accountName, userProfileId))
        {
            return query.Where(_ => false);
        }

        if (userProfileId is { } id)
        {
            query = query.Where(list => list.UserProfileId == id);
        }

        if (!string.IsNullOrWhiteSpace(accountName))
        {
            query = query.Where(list => list.AccountName == accountName);
        }

        return query;
    }

    private static IQueryable<MicrosoftTodoTaskCacheEntity> ApplyScope(
        IQueryable<MicrosoftTodoTaskCacheEntity> query,
        string? accountName,
        int? userProfileId)
    {
        if (!HasScope(accountName, userProfileId))
        {
            return query.Where(_ => false);
        }

        if (userProfileId is { } id)
        {
            query = query.Where(task => task.UserProfileId == id);
        }

        if (!string.IsNullOrWhiteSpace(accountName))
        {
            query = query.Where(task => task.AccountName == accountName);
        }

        return query;
    }

    private static bool HasScope(string? accountName, int? userProfileId) =>
        userProfileId is > 0 || !string.IsNullOrWhiteSpace(accountName);

    private static void EnsureWriteScope(string? accountName, int? userProfileId)
    {
        if (!HasScope(accountName, userProfileId))
        {
            throw new InvalidOperationException("Microsoft To Do cache writes require an account or user owner.");
        }
    }
}

file static class MicrosoftTodoCacheMapper
{
    public static MicrosoftTodoListCacheDto ToDto(this MicrosoftTodoListCacheEntity entity) => new()
    {
        Id = entity.Id,
        UserProfileId = entity.UserProfileId,
        AccountName = entity.AccountName,
        ExternalListId = entity.ExternalListId,
        DisplayName = entity.DisplayName,
        IsSelected = entity.IsSelected,
        LastRefreshedAt = entity.LastRefreshedAt
    };

    public static MicrosoftTodoListCacheEntity ToEntity(this MicrosoftTodoListCacheDto dto, string accountName, int? userProfileId = null) => new()
    {
        UserProfileId = userProfileId ?? dto.UserProfileId,
        AccountName = accountName,
        ExternalListId = dto.ExternalListId,
        DisplayName = dto.DisplayName,
        IsSelected = dto.IsSelected,
        LastRefreshedAt = dto.LastRefreshedAt == default ? DateTimeOffset.Now : dto.LastRefreshedAt
    };

    public static MicrosoftTodoTaskCacheDto ToDto(this MicrosoftTodoTaskCacheEntity entity) => new()
    {
        Id = entity.Id,
        UserProfileId = entity.UserProfileId,
        AccountName = entity.AccountName,
        ExternalListId = entity.ExternalListId,
        ExternalListName = entity.ExternalListName,
        ExternalTaskId = entity.ExternalTaskId,
        ETag = entity.ETag,
        Title = entity.Title,
        Body = entity.Body,
        Importance = entity.Importance,
        Status = entity.Status,
        Categories = entity.Categories,
        CreatedAt = entity.CreatedAt,
        LastModifiedAt = entity.LastModifiedAt,
        StartAt = entity.StartAt,
        DueAt = entity.DueAt,
        ReminderAt = entity.ReminderAt,
        IsReminderOn = entity.IsReminderOn,
        ChecklistCount = entity.ChecklistCount,
        CompletedChecklistCount = entity.CompletedChecklistCount,
        LastRefreshedAt = entity.LastRefreshedAt
    };

    public static MicrosoftTodoTaskCacheEntity ToEntity(this MicrosoftTodoTaskCacheDto dto, string accountName, string externalListId, int? userProfileId = null) => new()
    {
        UserProfileId = userProfileId ?? dto.UserProfileId,
        AccountName = accountName,
        ExternalListId = externalListId,
        ExternalListName = dto.ExternalListName,
        ExternalTaskId = dto.ExternalTaskId,
        ETag = dto.ETag,
        Title = dto.Title,
        Body = dto.Body,
        Importance = dto.Importance,
        Status = dto.Status,
        Categories = dto.Categories,
        CreatedAt = dto.CreatedAt,
        LastModifiedAt = dto.LastModifiedAt,
        StartAt = dto.StartAt,
        DueAt = dto.DueAt,
        ReminderAt = dto.ReminderAt,
        IsReminderOn = dto.IsReminderOn,
        ChecklistCount = dto.ChecklistCount,
        CompletedChecklistCount = dto.CompletedChecklistCount,
        LastRefreshedAt = dto.LastRefreshedAt == default ? DateTimeOffset.Now : dto.LastRefreshedAt
    };
}
