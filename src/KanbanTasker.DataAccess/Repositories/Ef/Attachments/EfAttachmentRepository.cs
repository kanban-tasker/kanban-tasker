using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfAttachmentRepository(IDbContextFactory<KanbanDbContext> dbContextFactory) : IAttachmentRepository
{
    public TaskAttachmentDto Add(TaskAttachmentDto attachment)
    {
        using var db = dbContextFactory.CreateDbContext();
        if (attachment.WorkspaceId <= 0)
        {
            attachment.WorkspaceId = db.Tasks.AsNoTracking()
                .Where(task => task.Id == attachment.TaskId && task.Board != null && task.Board.WorkspaceId != null)
                .Select(task => task.Board!.WorkspaceId!.Value)
                .SingleOrDefault();
        }

        attachment.OriginalFileName = string.IsNullOrWhiteSpace(attachment.OriginalFileName)
            ? attachment.FileName
            : attachment.OriginalFileName;
        attachment.StorageProvider = string.IsNullOrWhiteSpace(attachment.StorageProvider)
            ? "local"
            : attachment.StorageProvider;
        attachment.UploadStatus = string.IsNullOrWhiteSpace(attachment.UploadStatus)
            ? "active"
            : attachment.UploadStatus;

        var entity = attachment.ToEntity();
        db.Attachments.Add(entity);
        db.SaveChanges();
        return entity.ToDto();
    }

    public bool Delete(int id)
    {
        using var db = dbContextFactory.CreateDbContext();
        var entity = db.Attachments.SingleOrDefault(item => item.Id == id);
        if (entity == null)
        {
            return false;
        }

        db.Attachments.Remove(entity);
        db.SaveChanges();
        return true;
    }

    public List<TaskAttachmentDto> GetByTask(int taskId)
    {
        using var db = dbContextFactory.CreateDbContext();
        return db.Attachments.AsNoTracking()
            .Where(attachment =>
                attachment.TaskId == taskId &&
                attachment.DeletedAt == null &&
                attachment.UploadStatus == "active")
            .OrderBy(attachment => attachment.FileName)
            .AsEnumerable()
            .Select(attachment => attachment.ToDto())
            .ToList();
    }
}
