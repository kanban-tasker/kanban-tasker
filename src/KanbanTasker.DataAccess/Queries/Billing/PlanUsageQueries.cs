using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

/// <summary>
/// Defines the active, user-scoped records that consume hosted plan limits.
/// A child consumes quota only while every lifecycle-owning parent is active.
/// </summary>
public static class PlanUsageQueries
{
    public static IQueryable<WorkspaceEntity> ActiveWorkspaces(
        KanbanDbContext db,
        int userProfileId) =>
        db.Workspaces.AsNoTracking()
            .Where(workspace =>
                workspace.ArchivedAt == null &&
                workspace.Members.Any(member => member.UserProfileId == userProfileId));

    public static IQueryable<BoardEntity> ActiveBoards(
        KanbanDbContext db,
        int userProfileId) =>
        db.Boards.AsNoTracking()
            .Where(board =>
                board.ArchivedAt == null &&
                board.Workspace != null &&
                board.Workspace.ArchivedAt == null &&
                board.Workspace.Members.Any(member => member.UserProfileId == userProfileId));

    public static IQueryable<TaskEntity> ActiveTasks(
        KanbanDbContext db,
        int userProfileId) =>
        db.Tasks.AsNoTracking()
            .Where(task =>
                !task.IsArchived &&
                task.ArchivedAt == null &&
                task.Board != null &&
                task.Board.ArchivedAt == null &&
                task.Board.Workspace != null &&
                task.Board.Workspace.ArchivedAt == null &&
                task.Board.Workspace.Members.Any(member => member.UserProfileId == userProfileId));

    public static IQueryable<TaskListEntity> ActiveLists(
        KanbanDbContext db,
        int userProfileId) =>
        db.Lists.AsNoTracking()
            .Where(list =>
                list.ArchivedAt == null &&
                list.Workspace != null &&
                list.Workspace.ArchivedAt == null &&
                list.Workspace.Members.Any(member => member.UserProfileId == userProfileId));

    public static IQueryable<TaskListItemEntity> ActiveListItems(
        KanbanDbContext db,
        int userProfileId) =>
        db.ListItems.AsNoTracking()
            .Where(item =>
                item.ArchivedAt == null &&
                item.List != null &&
                item.List.ArchivedAt == null &&
                item.List.Workspace != null &&
                item.List.Workspace.ArchivedAt == null &&
                item.List.Workspace.Members.Any(member => member.UserProfileId == userProfileId));
}
