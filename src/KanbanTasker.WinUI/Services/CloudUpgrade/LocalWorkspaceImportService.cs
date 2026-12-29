using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Services.CloudUpgrade;

public sealed class LocalWorkspaceImportService(IDbContextFactory<KanbanDbContext> dbContextFactory)
{
    public async Task<WorkspaceImportResponseDto> ImportAsync(
        WorkspaceImportRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var name = NormalizeName(request.Workspace.Name);
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidOperationException("Workspace name is required.");
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        name = await ResolveWorkspaceNameAsync(db, name, cancellationToken);
        var workspace = new WorkspaceEntity
        {
            Name = name,
            Description = NormalizeDescription(request.Workspace.Description),
            Slug = CreateSlug(name),
            CreatedAt = request.Workspace.CreatedAt == default ? DateTimeOffset.Now : request.Workspace.CreatedAt,
            ArchivedAt = null
        };
        db.Workspaces.Add(workspace);
        await db.SaveChangesAsync(cancellationToken);

        var mappings = new WorkspaceImportMappingsDto
        {
            WorkspaceId = workspace.Id
        };

        foreach (var tag in request.Tags)
        {
            var entity = new TaskTagEntity
            {
                WorkspaceId = workspace.Id,
                Name = tag.Name,
                NormalizedName = string.IsNullOrWhiteSpace(tag.NormalizedName) ? NormalizeTag(tag.Name) : tag.NormalizedName,
                ColorHex = tag.ColorHex,
                CreatedAt = tag.CreatedAt == default ? DateTimeOffset.Now : tag.CreatedAt,
                UpdatedAt = tag.UpdatedAt == default ? DateTimeOffset.Now : tag.UpdatedAt
            };
            db.Tags.Add(entity);
            await db.SaveChangesAsync(cancellationToken);
            mappings.Tags[tag.Id] = entity.Id;
        }

        foreach (var board in request.Boards)
        {
            var entity = new BoardEntity
            {
                WorkspaceId = workspace.Id,
                Name = board.Name,
                Notes = board.Notes,
                CreatedAt = board.CreatedAt == default ? DateTimeOffset.Now : board.CreatedAt,
                ArchivedAt = board.ArchivedAt
            };
            db.Boards.Add(entity);
            await db.SaveChangesAsync(cancellationToken);
            mappings.Boards[board.Id] = entity.Id;
        }

        foreach (var column in request.Columns.Where(column => mappings.Boards.ContainsKey(column.BoardId)))
        {
            var entity = new ColumnEntity
            {
                BoardId = mappings.Boards[column.BoardId],
                ColumnName = column.ColumnName,
                Position = column.Position,
                MaxTaskLimit = column.MaxTaskLimit,
                Width = column.Width,
                ColorHex = column.ColorHex,
                IsArchive = column.IsArchive,
                IsCompleted = column.IsCompleted,
                IsFuture = column.IsFuture
            };
            db.Columns.Add(entity);
            await db.SaveChangesAsync(cancellationToken);
            mappings.Columns[column.Id] = entity.Id;
        }

        foreach (var task in request.Tasks.Where(task => mappings.Boards.ContainsKey(task.BoardId)))
        {
            var entity = new TaskEntity
            {
                BoardId = mappings.Boards[task.BoardId],
                CreatedAt = task.CreatedAt,
                UpdatedAt = task.UpdatedAt,
                StartAt = task.StartAt,
                DueAt = task.DueAt,
                EndAt = task.EndAt,
                FinishedAt = task.FinishedAt,
                ArchivedAt = task.ArchivedAt,
                ReminderOffsetMinutes = task.ReminderOffsetMinutes,
                Title = task.Title,
                Description = task.Description,
                Category = task.Category,
                PositionKey = task.PositionKey,
                ColorKey = task.ColorKey,
                Tags = task.Tags,
                IsArchived = task.IsArchived,
                IsTitleCollapsed = task.IsTitleCollapsed,
                RecurrenceKind = task.RecurrenceKind,
                RecurrenceBehavior = task.RecurrenceBehavior,
                RecurrenceInterval = task.RecurrenceInterval,
                RecurrenceTargetColumn = task.RecurrenceTargetColumn
            };
            db.Tasks.Add(entity);
            await db.SaveChangesAsync(cancellationToken);
            mappings.Tasks[task.Id] = entity.Id;
        }

        foreach (var task in request.Tasks.Where(task => task.RecurrenceSourceTaskId is { } sourceId
                                                         && mappings.Tasks.ContainsKey(task.Id)
                                                         && mappings.Tasks.ContainsKey(sourceId)))
        {
            var entity = await db.Tasks.SingleAsync(item => item.Id == mappings.Tasks[task.Id], cancellationToken);
            entity.RecurrenceSourceTaskId = mappings.Tasks[task.RecurrenceSourceTaskId!.Value];
        }

        foreach (var step in request.Steps.Where(step => mappings.Tasks.ContainsKey(step.TaskId)))
        {
            var entity = new TaskStepEntity
            {
                TaskId = mappings.Tasks[step.TaskId],
                Title = step.Title,
                IsComplete = step.IsComplete,
                Position = step.Position,
                CompletedAt = step.CompletedAt
            };
            db.Steps.Add(entity);
            await db.SaveChangesAsync(cancellationToken);
            mappings.Steps[step.Id] = entity.Id;
        }

        foreach (var activity in request.ActivityEntries.Where(activity => mappings.Tasks.ContainsKey(activity.TaskId) && activity.DeletedAt == null))
        {
            var entity = new TaskActivityEntryEntity
            {
                TaskId = mappings.Tasks[activity.TaskId],
                Body = activity.Body,
                AuthorUserProfileId = null,
                AuthorDisplayName = string.IsNullOrWhiteSpace(activity.AuthorDisplayName) ? "You" : activity.AuthorDisplayName,
                CreatedAt = activity.CreatedAt == default ? DateTimeOffset.Now : activity.CreatedAt,
                UpdatedAt = activity.UpdatedAt,
                DeletedAt = null
            };
            db.TaskActivityEntries.Add(entity);
            await db.SaveChangesAsync(cancellationToken);
            mappings.ActivityEntries[activity.Id] = entity.Id;
        }

        foreach (var note in request.NoteVersions.Where(note => mappings.Tasks.ContainsKey(note.TaskId)))
        {
            var entity = new TaskNoteVersionEntity
            {
                TaskId = mappings.Tasks[note.TaskId],
                Content = note.Content,
                DocumentPath = note.DocumentPath,
                Version = note.Version,
                CreatedAt = note.CreatedAt == default ? DateTimeOffset.Now : note.CreatedAt
            };
            db.NoteVersions.Add(entity);
            await db.SaveChangesAsync(cancellationToken);
            mappings.NoteVersions[note.Id] = entity.Id;
        }

        foreach (var dependency in request.Dependencies.Where(dependency =>
                     mappings.Tasks.ContainsKey(dependency.BlockingTaskId)
                     && mappings.Tasks.ContainsKey(dependency.BlockedTaskId)))
        {
            var entity = new TaskDependencyEntity
            {
                BlockingTaskId = mappings.Tasks[dependency.BlockingTaskId],
                BlockedTaskId = mappings.Tasks[dependency.BlockedTaskId],
                CreatedAt = dependency.CreatedAt == default ? DateTimeOffset.Now : dependency.CreatedAt
            };
            db.Dependencies.Add(entity);
            await db.SaveChangesAsync(cancellationToken);
            mappings.Dependencies[dependency.Id] = entity.Id;
        }

        foreach (var list in request.Lists)
        {
            var entity = new TaskListEntity
            {
                WorkspaceId = workspace.Id,
                Name = list.Name,
                NormalizedName = NormalizeName(list.Name).ToUpperInvariant(),
                Notes = list.Notes,
                ColorHex = list.ColorHex,
                IconKey = list.IconKey,
                SortOrder = list.SortOrder,
                CreatedAt = list.CreatedAt == default ? DateTimeOffset.Now : list.CreatedAt,
                UpdatedAt = list.UpdatedAt,
                ArchivedAt = list.ArchivedAt
            };
            db.Lists.Add(entity);
            await db.SaveChangesAsync(cancellationToken);
            mappings.Lists[list.Id] = entity.Id;
        }

        foreach (var item in request.ListItems.Where(item => mappings.Lists.ContainsKey(item.ListId)))
        {
            var entity = new TaskListItemEntity
            {
                ListId = mappings.Lists[item.ListId],
                Title = item.Title,
                Notes = item.Notes,
                Tags = item.Tags,
                IsCompleted = item.IsCompleted,
                SortOrder = item.SortOrder,
                DueAt = item.DueAt,
                CompletedAt = item.CompletedAt,
                CreatedAt = item.CreatedAt == default ? DateTimeOffset.Now : item.CreatedAt,
                UpdatedAt = item.UpdatedAt,
                ArchivedAt = item.ArchivedAt,
                RecurrenceKind = item.RecurrenceKind,
                RecurrenceInterval = item.RecurrenceInterval
            };
            db.ListItems.Add(entity);
            await db.SaveChangesAsync(cancellationToken);
            mappings.ListItems[item.Id] = entity.Id;
        }

        foreach (var item in request.ListItems.Where(item => item.RecurrenceSourceItemId is { } sourceId
                                                             && mappings.ListItems.ContainsKey(item.Id)
                                                             && mappings.ListItems.ContainsKey(sourceId)))
        {
            var entity = await db.ListItems.SingleAsync(row => row.Id == mappings.ListItems[item.Id], cancellationToken);
            entity.RecurrenceSourceItemId = mappings.ListItems[item.RecurrenceSourceItemId!.Value];
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new WorkspaceImportResponseDto
        {
            Workspace = new WorkspaceDto
            {
                Id = workspace.Id,
                Name = workspace.Name,
                Description = workspace.Description,
                Slug = workspace.Slug,
                Role = "Owner",
                CreatedAt = workspace.CreatedAt,
                ArchivedAt = workspace.ArchivedAt,
                BoardCount = mappings.Boards.Count,
                ListCount = mappings.Lists.Count
            },
            Counts = new WorkspaceImportCountsDto
            {
                Boards = mappings.Boards.Count,
                Columns = mappings.Columns.Count,
                Tasks = mappings.Tasks.Count,
                Steps = mappings.Steps.Count,
                ActivityEntries = mappings.ActivityEntries.Count,
                NoteVersions = mappings.NoteVersions.Count,
                Dependencies = mappings.Dependencies.Count,
                Tags = mappings.Tags.Count,
                Lists = mappings.Lists.Count,
                ListItems = mappings.ListItems.Count,
                AttachmentsSkipped = request.AttachmentCount
            },
            Mappings = mappings
        };
    }

    private static async Task<string> ResolveWorkspaceNameAsync(
        KanbanDbContext db,
        string desiredName,
        CancellationToken cancellationToken)
    {
        var existing = await db.Workspaces.AsNoTracking()
            .Where(workspace => workspace.ArchivedAt == null)
            .Select(workspace => workspace.Name)
            .ToListAsync(cancellationToken);
        if (!existing.Contains(desiredName, StringComparer.OrdinalIgnoreCase))
        {
            return desiredName;
        }

        var baseName = $"{desiredName} (Cloud copy)";
        var candidate = baseName;
        var suffix = 2;
        while (existing.Contains(candidate, StringComparer.OrdinalIgnoreCase))
        {
            candidate = $"{baseName} {suffix++}";
        }

        return candidate;
    }

    private static string NormalizeName(string? value)
    {
        var normalized = value?.Trim() ?? string.Empty;
        return normalized.Length > 160 ? normalized[..160] : normalized;
    }

    private static string NormalizeDescription(string? value)
    {
        var normalized = value?.Trim() ?? string.Empty;
        return normalized.Length > 500 ? normalized[..500] : normalized;
    }

    private static string NormalizeTag(string? value) => (value ?? string.Empty).Trim().ToUpperInvariant();

    private static string CreateSlug(string name)
    {
        var slug = new string(name.ToLowerInvariant().Select(character => char.IsLetterOrDigit(character) ? character : '-').ToArray());
        slug = string.Join('-', slug.Split('-', StringSplitOptions.RemoveEmptyEntries));
        return $"{(string.IsNullOrWhiteSpace(slug) ? "workspace" : slug)}-{Guid.NewGuid():N}";
    }
}
