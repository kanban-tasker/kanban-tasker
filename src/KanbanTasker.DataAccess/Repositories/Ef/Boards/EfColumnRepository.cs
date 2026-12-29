using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfColumnRepository(IDbContextFactory<KanbanDbContext> dbContextFactory) : IColumnRepository
{
    public List<ColumnDto> GetByBoard(int boardId)
    {
        using var db = dbContextFactory.CreateDbContext();
        return db.Columns.AsNoTracking()
            .Where(column => column.BoardId == boardId)
            .OrderBy(column => column.Position)
            .AsEnumerable()
            .Select(column => column.ToDto())
            .ToList();
    }

    public ColumnDto? Get(int id, int boardId)
    {
        using var db = dbContextFactory.CreateDbContext();
        return db.Columns.AsNoTracking().SingleOrDefault(column => column.Id == id && column.BoardId == boardId)?.ToDto();
    }

    public ColumnDto Add(ColumnDto column)
    {
        using var db = dbContextFactory.CreateDbContext();
        var entity = column.ToEntity();
        db.Columns.Add(entity);
        db.SaveChanges();
        return entity.ToDto();
    }

    public void AddRange(IEnumerable<ColumnDto> columns)
    {
        using var db = dbContextFactory.CreateDbContext();
        db.Columns.AddRange(columns.Select(column => column.ToEntity()));
        db.SaveChanges();
    }

    public bool Update(ColumnDto column)
    {
        using var db = dbContextFactory.CreateDbContext();
        var entity = db.Columns.SingleOrDefault(item => item.Id == column.Id && item.BoardId == column.BoardId);
        if (entity == null)
        {
            return false;
        }

        entity.Apply(column);
        db.SaveChanges();
        return true;
    }

    public bool Delete(int id, int boardId)
    {
        using var db = dbContextFactory.CreateDbContext();
        var entity = db.Columns.SingleOrDefault(item => item.Id == id && item.BoardId == boardId);
        if (entity == null)
        {
            return false;
        }

        db.Columns.Remove(entity);
        db.SaveChanges();
        return true;
    }

    public int DeleteByBoards(IReadOnlyList<int> boardIds)
    {
        using var db = dbContextFactory.CreateDbContext();
        var columns = db.Columns.Where(column => boardIds.Contains(column.BoardId)).ToList();
        db.Columns.RemoveRange(columns);
        db.SaveChanges();
        return columns.Count;
    }

    public bool AnyForBoard(int boardId)
    {
        using var db = dbContextFactory.CreateDbContext();
        return db.Columns.Any(column => column.BoardId == boardId);
    }

    public int? GetLastPosition(int boardId)
    {
        using var db = dbContextFactory.CreateDbContext();
        return db.Columns
            .Where(item => item.BoardId == boardId)
            .OrderByDescending(item => item.Position)
            .Select(item => (int?)item.Position)
            .FirstOrDefault();
    }

    public void Reorder(int boardId, IReadOnlyList<int> orderedColumnIds)
    {
        using var db = dbContextFactory.CreateDbContext();
        var columns = db.Columns.Where(column => column.BoardId == boardId).ToList();
        for (var i = 0; i < orderedColumnIds.Count; i++)
        {
            var column = columns.SingleOrDefault(item => item.Id == orderedColumnIds[i]);
            if (column != null)
            {
                column.Position = i;
            }
        }

        db.SaveChanges();
    }

    public string? FindFutureOrFirstColumn(int boardId)
    {
        using var db = dbContextFactory.CreateDbContext();
        return db.Columns.Where(column => column.BoardId == boardId && (column.IsFuture || column.ColumnName.Contains("Future")))
            .OrderBy(column => column.Position)
            .Select(column => column.ColumnName)
            .FirstOrDefault()
            ?? db.Columns.Where(column => column.BoardId == boardId).OrderBy(column => column.Position).Select(column => column.ColumnName).FirstOrDefault();
    }

    public void Reindex(int boardId)
    {
        using var db = dbContextFactory.CreateDbContext();
        var columns = db.Columns.Where(column => column.BoardId == boardId).OrderBy(column => column.Position).ToList();
        for (var i = 0; i < columns.Count; i++)
        {
            columns[i].Position = i;
        }

        db.SaveChanges();
    }
}
