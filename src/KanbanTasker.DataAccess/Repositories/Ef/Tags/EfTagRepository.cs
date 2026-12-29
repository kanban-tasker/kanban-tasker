using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfTagRepository(IDbContextFactory<KanbanDbContext> dbContextFactory) : ITagRepository
{
    private static readonly string[] DefaultColors =
    [
        "#0C66E4", "#22A06B", "#F5CD47", "#FEA362", "#F87168",
        "#9F8FEF", "#579DFF", "#60C6D2", "#94C748", "#E774BB"
    ];

    public List<TaskTagDto> GetAll(int? workspaceId = null)
    {
        using var db = dbContextFactory.CreateDbContext();
        var assignedNames = QueryTasksForWorkspace(db, workspaceId)
            .Select(task => task.Tags)
            .AsEnumerable()
            .Concat(QueryListItemsForWorkspace(db, workspaceId)
                .Select(item => item.Tags)
                .AsEnumerable())
            .SelectMany(SplitTags)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var existingNames = db.Tags.AsNoTracking()
            .Where(tag => tag.WorkspaceId == workspaceId)
            .Select(tag => tag.NormalizedName)
            .ToHashSet(StringComparer.Ordinal);
        var addedTag = false;
        foreach (var name in assignedNames)
        {
            var normalizedName = NormalizeName(name);
            if (!existingNames.Add(normalizedName))
            {
                continue;
            }

            db.Tags.Add(new TaskTagEntity
            {
                WorkspaceId = workspaceId,
                Name = name,
                NormalizedName = normalizedName,
                ColorHex = DefaultColorFor(name),
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            addedTag = true;
        }

        if (addedTag)
        {
            db.SaveChanges();
        }

        return db.Tags.AsNoTracking()
            .Where(tag => tag.WorkspaceId == workspaceId)
            .OrderBy(tag => tag.Name)
            .AsEnumerable()
            .Select(tag => tag.ToDto())
            .ToList();
    }

    public TaskTagDto Save(TaskTagDto tag)
    {
        using var db = dbContextFactory.CreateDbContext();
        var name = tag.Name.Trim();
        var normalizedName = NormalizeName(name);
        var workspaceId = tag.WorkspaceId;
        var entity = tag.Id > 0
            ? db.Tags.SingleOrDefault(item => item.Id == tag.Id && item.WorkspaceId == workspaceId)
            : db.Tags.SingleOrDefault(item => item.WorkspaceId == workspaceId && item.NormalizedName == normalizedName);
        if (entity == null)
        {
            entity = tag.ToEntity();
            entity.WorkspaceId = workspaceId;
            entity.Name = name;
            entity.NormalizedName = normalizedName;
            entity.ColorHex = NormalizeColor(tag.ColorHex, name);
            entity.CreatedAt = DateTimeOffset.UtcNow;
            entity.UpdatedAt = DateTimeOffset.UtcNow;
            db.Tags.Add(entity);
        }
        else
        {
            var previousName = entity.Name;
            entity.Name = name;
            entity.NormalizedName = normalizedName;
            entity.ColorHex = NormalizeColor(tag.ColorHex, name);
            entity.UpdatedAt = DateTimeOffset.UtcNow;
            if (!previousName.Equals(name, StringComparison.Ordinal))
            {
                RenameTaskTagReferences(db, workspaceId, previousName, name);
            }
        }

        db.SaveChanges();
        return entity.ToDto();
    }

    public void Delete(int id, bool removeFromTasks)
    {
        using var db = dbContextFactory.CreateDbContext();
        var entity = db.Tags.SingleOrDefault(tag => tag.Id == id);
        if (entity == null)
        {
            return;
        }

        if (removeFromTasks)
        {
            RemoveTaskTagReferences(db, entity.WorkspaceId, entity.Name);
        }

        db.Tags.Remove(entity);
        db.SaveChanges();
    }

    public List<TaskTagDto> UpsertNames(IEnumerable<string> names, int? workspaceId = null)
    {
        using var db = dbContextFactory.CreateDbContext();
        foreach (var rawName in names.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var name = rawName.Trim();
            var normalizedName = NormalizeName(name);
            var entity = db.Tags.SingleOrDefault(item => item.WorkspaceId == workspaceId && item.NormalizedName == normalizedName);
            if (entity == null)
            {
                entity = new TaskTagEntity
                {
                    WorkspaceId = workspaceId,
                    Name = name,
                    NormalizedName = normalizedName,
                    ColorHex = DefaultColorFor(name),
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow
                };
                db.Tags.Add(entity);
            }
        }

        db.SaveChanges();
        return db.Tags.AsNoTracking()
            .Where(tag => tag.WorkspaceId == workspaceId)
            .OrderBy(tag => tag.Name)
            .AsEnumerable()
            .Select(tag => tag.ToDto())
            .ToList();
    }

    private static string NormalizeName(string name) => name.Trim().ToUpperInvariant();

    private static string NormalizeColor(string? colorHex, string name) =>
        IsValidColor(colorHex) ? colorHex!.Trim() : DefaultColorFor(name);

    private static bool IsValidColor(string? colorHex)
    {
        if (string.IsNullOrWhiteSpace(colorHex))
        {
            return false;
        }

        var color = colorHex.Trim();
        return color.Length == 7 &&
            color[0] == '#' &&
            color.Skip(1).All(Uri.IsHexDigit);
    }

    private static string DefaultColorFor(string name)
    {
        var hash = StringComparer.OrdinalIgnoreCase.GetHashCode(name.Trim());
        return DefaultColors[Math.Abs(hash % DefaultColors.Length)];
    }

    private static void RenameTaskTagReferences(KanbanDbContext db, int? workspaceId, string oldName, string newName)
    {
        foreach (var task in QueryTasksForWorkspace(db, workspaceId).Where(task => task.Tags != string.Empty))
        {
            task.Tags = JoinTags(SplitTags(task.Tags).Select(tag => tag.Equals(oldName, StringComparison.OrdinalIgnoreCase) ? newName : tag));
        }

        foreach (var item in QueryListItemsForWorkspace(db, workspaceId).Where(item => item.Tags != string.Empty))
        {
            item.Tags = JoinTags(SplitTags(item.Tags).Select(tag => tag.Equals(oldName, StringComparison.OrdinalIgnoreCase) ? newName : tag));
        }
    }

    private static void RemoveTaskTagReferences(KanbanDbContext db, int? workspaceId, string name)
    {
        foreach (var task in QueryTasksForWorkspace(db, workspaceId).Where(task => task.Tags != string.Empty))
        {
            task.Tags = JoinTags(SplitTags(task.Tags).Where(tag => !tag.Equals(name, StringComparison.OrdinalIgnoreCase)));
        }

        foreach (var item in QueryListItemsForWorkspace(db, workspaceId).Where(item => item.Tags != string.Empty))
        {
            item.Tags = JoinTags(SplitTags(item.Tags).Where(tag => !tag.Equals(name, StringComparison.OrdinalIgnoreCase)));
        }
    }

    private static IQueryable<TaskEntity> QueryTasksForWorkspace(KanbanDbContext db, int? workspaceId)
    {
        return workspaceId == null
            ? db.Tasks
            : db.Tasks.Where(task => task.Board != null && task.Board.WorkspaceId == workspaceId);
    }

    private static IQueryable<TaskListItemEntity> QueryListItemsForWorkspace(KanbanDbContext db, int? workspaceId)
    {
        return workspaceId == null
            ? db.ListItems
            : db.ListItems.Where(item => item.List != null && item.List.WorkspaceId == workspaceId);
    }

    private static IEnumerable<string> SplitTags(string tags) =>
        (tags ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Distinct(StringComparer.OrdinalIgnoreCase);

    private static string JoinTags(IEnumerable<string> tags) => string.Join(",", tags);
}
