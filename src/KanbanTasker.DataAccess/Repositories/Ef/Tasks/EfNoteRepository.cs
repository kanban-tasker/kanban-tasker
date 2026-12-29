using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfNoteRepository(IDbContextFactory<KanbanDbContext> dbContextFactory) : INoteRepository
{
    public int GetNextVersion(int taskId)
    {
        using var db = dbContextFactory.CreateDbContext();
        return (db.NoteVersions.Where(item => item.TaskId == taskId).Select(item => (int?)item.Version).Max() ?? 0) + 1;
    }

    public TaskNoteVersionDto Add(TaskNoteVersionDto noteVersion)
    {
        using var db = dbContextFactory.CreateDbContext();
        var entity = noteVersion.ToEntity();
        db.NoteVersions.Add(entity);
        db.SaveChanges();
        return entity.ToDto();
    }

    public List<TaskNoteVersionDto> GetByTask(int taskId)
    {
        using var db = dbContextFactory.CreateDbContext();
        return db.NoteVersions.AsNoTracking()
            .Where(note => note.TaskId == taskId)
            .OrderByDescending(note => note.Version)
            .AsEnumerable()
            .Select(note => note.ToDto())
            .ToList();
    }
}
