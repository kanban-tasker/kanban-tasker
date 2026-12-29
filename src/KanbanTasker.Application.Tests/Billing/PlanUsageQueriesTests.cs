using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace KanbanTasker.Application.Tests.Billing;

public sealed class PlanUsageQueriesTests
{
    [Fact]
    public async Task ActiveUsage_RequiresEveryParentToBeActive_AndScopesSharedMembership()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<KanbanDbContext>()
            .UseSqlite(connection)
            .Options;

        await using var db = new KanbanDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var firstUser = CreateUser("first");
        var secondUser = CreateUser("second");
        var unrelatedUser = CreateUser("unrelated");
        var activeWorkspace = CreateWorkspace("active");
        var archivedWorkspace = CreateWorkspace("archived", DateTimeOffset.UtcNow);
        var unrelatedWorkspace = CreateWorkspace("unrelated");
        db.AddRange(firstUser, secondUser, unrelatedUser, activeWorkspace, archivedWorkspace, unrelatedWorkspace);
        await db.SaveChangesAsync();

        db.WorkspaceMembers.AddRange(
            CreateMember(activeWorkspace.Id, firstUser.Id),
            CreateMember(activeWorkspace.Id, secondUser.Id),
            CreateMember(archivedWorkspace.Id, firstUser.Id),
            CreateMember(archivedWorkspace.Id, secondUser.Id),
            CreateMember(unrelatedWorkspace.Id, unrelatedUser.Id));

        var activeBoard = new BoardEntity { WorkspaceId = activeWorkspace.Id, Name = "Active board" };
        var archivedBoard = new BoardEntity
        {
            WorkspaceId = activeWorkspace.Id,
            Name = "Archived board",
            ArchivedAt = DateTimeOffset.UtcNow
        };
        var boardInArchivedWorkspace = new BoardEntity { WorkspaceId = archivedWorkspace.Id, Name = "Hidden board" };
        var unrelatedBoard = new BoardEntity { WorkspaceId = unrelatedWorkspace.Id, Name = "Other board" };
        db.Boards.AddRange(activeBoard, archivedBoard, boardInArchivedWorkspace, unrelatedBoard);

        var activeList = CreateList(activeWorkspace.Id, "Active list");
        var archivedList = new TaskListEntity
        {
            WorkspaceId = activeWorkspace.Id,
            Name = "Archived list",
            NormalizedName = "ARCHIVED LIST",
            ArchivedAt = DateTimeOffset.UtcNow
        };
        var listInArchivedWorkspace = CreateList(archivedWorkspace.Id, "Hidden list");
        var unrelatedList = CreateList(unrelatedWorkspace.Id, "Other list");
        db.Lists.AddRange(activeList, archivedList, listInArchivedWorkspace, unrelatedList);
        await db.SaveChangesAsync();

        db.Tasks.AddRange(
            CreateTask(activeBoard.Id, "Active task"),
            CreateTask(activeBoard.Id, "Completed task", finishedAt: DateTimeOffset.UtcNow),
            CreateTask(activeBoard.Id, "Archived flag", isArchived: true),
            CreateTask(activeBoard.Id, "Archived timestamp", archivedAt: DateTimeOffset.UtcNow),
            CreateTask(archivedBoard.Id, "Task under archived board"),
            CreateTask(boardInArchivedWorkspace.Id, "Task under archived workspace"),
            CreateTask(unrelatedBoard.Id, "Unrelated task"));
        db.ListItems.AddRange(
            CreateListItem(activeList.Id, "Active item"),
            CreateListItem(activeList.Id, "Completed item", isCompleted: true),
            CreateListItem(activeList.Id, "Archived item", archivedAt: DateTimeOffset.UtcNow),
            CreateListItem(archivedList.Id, "Item under archived list"),
            CreateListItem(listInArchivedWorkspace.Id, "Item under archived workspace"),
            CreateListItem(unrelatedList.Id, "Unrelated item"));
        await db.SaveChangesAsync();

        await AssertUsageAsync(db, firstUser.Id, workspaces: 1, boards: 1, tasks: 2, lists: 1, listItems: 2);
        await AssertUsageAsync(db, secondUser.Id, workspaces: 1, boards: 1, tasks: 2, lists: 1, listItems: 2);
        await AssertUsageAsync(db, unrelatedUser.Id, workspaces: 1, boards: 1, tasks: 1, lists: 1, listItems: 1);

        archivedWorkspace.ArchivedAt = null;
        archivedBoard.ArchivedAt = null;
        archivedList.ArchivedAt = null;
        await db.SaveChangesAsync();

        await AssertUsageAsync(db, firstUser.Id, workspaces: 2, boards: 3, tasks: 4, lists: 3, listItems: 4);
        await AssertUsageAsync(db, secondUser.Id, workspaces: 2, boards: 3, tasks: 4, lists: 3, listItems: 4);
    }

    private static async Task AssertUsageAsync(
        KanbanDbContext db,
        int userProfileId,
        int workspaces,
        int boards,
        int tasks,
        int lists,
        int listItems)
    {
        Assert.Equal(workspaces, await PlanUsageQueries.ActiveWorkspaces(db, userProfileId).CountAsync());
        Assert.Equal(boards, await PlanUsageQueries.ActiveBoards(db, userProfileId).CountAsync());
        Assert.Equal(tasks, await PlanUsageQueries.ActiveTasks(db, userProfileId).CountAsync());
        Assert.Equal(lists, await PlanUsageQueries.ActiveLists(db, userProfileId).CountAsync());
        Assert.Equal(listItems, await PlanUsageQueries.ActiveListItems(db, userProfileId).CountAsync());
    }

    private static UserProfileEntity CreateUser(string key) => new()
    {
        Provider = "MicrosoftEntra",
        SubjectId = $"subject-{key}",
        DisplayName = key,
        Email = $"{key}@example.com"
    };

    private static WorkspaceEntity CreateWorkspace(string key, DateTimeOffset? archivedAt = null) => new()
    {
        Name = key,
        Slug = $"workspace-{key}",
        ArchivedAt = archivedAt
    };

    private static WorkspaceMemberEntity CreateMember(int workspaceId, int userProfileId) => new()
    {
        WorkspaceId = workspaceId,
        UserProfileId = userProfileId,
        Role = "Owner"
    };

    private static TaskEntity CreateTask(
        int boardId,
        string title,
        bool isArchived = false,
        DateTimeOffset? archivedAt = null,
        DateTimeOffset? finishedAt = null) => new()
    {
        BoardId = boardId,
        Title = title,
        Category = "Open",
        IsArchived = isArchived,
        ArchivedAt = archivedAt,
        FinishedAt = finishedAt
    };

    private static TaskListEntity CreateList(int workspaceId, string name) => new()
    {
        WorkspaceId = workspaceId,
        Name = name,
        NormalizedName = name.ToUpperInvariant()
    };

    private static TaskListItemEntity CreateListItem(
        int listId,
        string title,
        bool isCompleted = false,
        DateTimeOffset? archivedAt = null) => new()
    {
        ListId = listId,
        Title = title,
        IsCompleted = isCompleted,
        ArchivedAt = archivedAt
    };
}
