using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess;

public sealed class KanbanDatabaseInitializer(IDbContextFactory<KanbanDbContext> dbContextFactory)
{
    public void Initialize()
    {
        using var db = dbContextFactory.CreateDbContext();
        SqliteLegacyTableNameNormalizer.Normalize(db);
        db.Database.Migrate();
        EnsureDefaultWorkspace(db);

        if (db.Boards.Any())
        {
            return;
        }

        var workspaceId = db.Workspaces.OrderBy(item => item.Id).Select(item => item.Id).First();
        var board = new BoardEntity
        {
            WorkspaceId = workspaceId,
            Name = "Personal Tasks",
            Notes = "Your first local Kanban Tasker board."
        };

        db.Boards.Add(board);
        db.SaveChanges();

        db.Columns.AddRange(CreateDefaultColumns(board.Id).Select(column => column.ToEntity()));
        db.Tasks.AddRange(
            new TaskEntity
            {
                BoardId = board.Id,
                Title = "Add your first task",
                Description = "Tap this card to edit it, or use the add button for a new task.",
                Category = "Open",
                PositionKey = TaskOrdering.PositionKeyStep,
                ColorKey = "Medium",
                Tags = "Getting Started",
                CreatedAt = DateTimeOffset.Now,
                ReminderOffsetMinutes = -1
            },
            new TaskEntity
            {
                BoardId = board.Id,
                Title = "Drag cards between columns",
                Description = "Card order and status are saved in the local database.",
                Category = "In Progress",
                PositionKey = TaskOrdering.PositionKeyStep,
                ColorKey = "Low",
                Tags = "Workflow",
                CreatedAt = DateTimeOffset.Now,
                ReminderOffsetMinutes = -1
            });
        db.SaveChanges();
    }

    private static void EnsureDefaultWorkspace(KanbanDbContext db)
    {
        var workspace = db.Workspaces.OrderBy(item => item.Id).FirstOrDefault();
        if (workspace == null)
        {
            workspace = new WorkspaceEntity
            {
                Name = "My Workspace",
                Slug = "local-default"
            };
            db.Workspaces.Add(workspace);
            db.SaveChanges();
        }

        var changed = false;
        foreach (var board in db.Boards.Where(item => item.WorkspaceId == null))
        {
            board.WorkspaceId = workspace.Id;
            changed = true;
        }

        foreach (var list in db.Lists.Where(item => item.WorkspaceId == null))
        {
            list.WorkspaceId = workspace.Id;
            changed = true;
        }

        foreach (var tag in db.Tags.Where(item => item.WorkspaceId == null))
        {
            tag.WorkspaceId = workspace.Id;
            changed = true;
        }

        if (changed)
        {
            db.SaveChanges();
        }
    }

    public static IReadOnlyList<ColumnDto> CreateDefaultColumns(int boardId)
    {
        string[] names = ["Backlog", "Open", "In Progress", "Review", "Closed"];
        return names
            .Select((name, index) => new ColumnDto
            {
                BoardId = boardId,
                ColumnName = name,
                Position = index,
                MaxTaskLimit = 10,
                Width = 260,
                ColorHex = string.Empty,
                IsArchive = name.Equals("Archive", StringComparison.OrdinalIgnoreCase),
                IsCompleted = name.Contains("Closed", StringComparison.OrdinalIgnoreCase) || name.Contains("Done", StringComparison.OrdinalIgnoreCase),
                IsFuture = name.Contains("Future", StringComparison.OrdinalIgnoreCase)
            })
            .ToList();
    }

}
