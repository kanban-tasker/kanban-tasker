using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfBoardRepository(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IWorkspaceContext workspaceContext) : IBoardRepository
{
    internal EfBoardRepository ForWorkspace(IWorkspaceContext capturedWorkspace) =>
        new(dbContextFactory, capturedWorkspace);

    public List<BoardDto> GetBoards(bool includeActiveTasks)
    {
        using var db = dbContextFactory.CreateDbContext();
        var workspaceId = workspaceContext.CurrentWorkspaceId;
        var query = db.Boards.AsNoTracking().Where(board => board.WorkspaceId == workspaceId);
        if (includeActiveTasks)
        {
            query = query.Include(board => board.Tasks.Where(task => !task.IsArchived).OrderBy(task => task.PositionKey).ThenBy(task => task.Id));
        }

        return query
            .OrderBy(board => board.Name)
            .AsEnumerable()
            .Select(board => board.ToDto(includeTasks: includeActiveTasks))
            .ToList();
    }

    public BoardDto? GetBoard(int boardId)
    {
        using var db = dbContextFactory.CreateDbContext();
        var workspaceId = workspaceContext.CurrentWorkspaceId;
        return db.Boards.AsNoTracking()
            .SingleOrDefault(board => board.Id == boardId && board.WorkspaceId == workspaceId)
            ?.ToDto(includeTasks: false);
    }

    public BoardDto Add(BoardDto board)
    {
        using var db = dbContextFactory.CreateDbContext();
        board.WorkspaceId = workspaceContext.CurrentWorkspaceId;
        var entity = board.ToEntity();
        db.Boards.Add(entity);
        db.SaveChanges();
        return entity.ToDto(includeTasks: false);
    }

    public bool Update(BoardDto board)
    {
        using var db = dbContextFactory.CreateDbContext();
        var workspaceId = workspaceContext.CurrentWorkspaceId;
        var entity = db.Boards.SingleOrDefault(item => item.Id == board.Id && item.WorkspaceId == workspaceId);
        if (entity == null)
        {
            return false;
        }

        entity.Apply(board);
        db.SaveChanges();
        return true;
    }

    public bool Delete(int boardId)
    {
        using var db = dbContextFactory.CreateDbContext();
        var workspaceId = workspaceContext.CurrentWorkspaceId;
        var entity = db.Boards.SingleOrDefault(item => item.Id == boardId && item.WorkspaceId == workspaceId);
        if (entity == null)
        {
            return false;
        }

        db.Boards.Remove(entity);
        db.Columns.RemoveRange(db.Columns.Where(column => column.BoardId == boardId));
        db.SaveChanges();
        return true;
    }

    public int DeleteMany(IReadOnlyList<int> boardIds)
    {
        using var db = dbContextFactory.CreateDbContext();
        var workspaceId = workspaceContext.CurrentWorkspaceId;
        var boards = db.Boards.Where(board => boardIds.Contains(board.Id) && board.WorkspaceId == workspaceId).ToList();
        db.Boards.RemoveRange(boards);
        db.Columns.RemoveRange(db.Columns.Where(column => boardIds.Contains(column.BoardId)));
        db.SaveChanges();
        return boards.Count;
    }

    public bool Any()
    {
        using var db = dbContextFactory.CreateDbContext();
        var workspaceId = workspaceContext.CurrentWorkspaceId;
        return db.Boards.Any(board => board.WorkspaceId == workspaceId);
    }
}
