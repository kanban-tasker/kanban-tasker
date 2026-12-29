using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace KanbanTasker.DataAccess.Queries;

public static class AttachmentMutationLock
{
    public static async Task<IDbContextTransaction> BeginAsync(KanbanDbContext db, int workspaceId, int attachmentId, CancellationToken cancellationToken)
    {
        var ownerId = await db.Attachments.Where(item => item.WorkspaceId == workspaceId && item.Id == attachmentId)
            .Select(item => item.UploadedByUserProfileId).SingleOrDefaultAsync(cancellationToken);
        if (ownerId is { } owner) return await ProfileMutationLock.BeginAsync(db, owner, cancellationToken);

        // Pre-ownership attachment rows can be touched by any workspace member. Use deterministic
        // member locks so their completion/cancellation and the cleanup worker still serialize.
        var members = await db.WorkspaceMembers.Where(item => item.WorkspaceId == workspaceId)
            .Select(item => item.UserProfileId).Distinct().OrderBy(id => id).ToArrayAsync(cancellationToken);
        if (members.Length == 0)
            throw new UnauthorizedAccessException("No workspace account is available to serialize this attachment operation.");
        var isolation = db.Database.IsSqlite() ? IsolationLevel.Serializable : IsolationLevel.ReadCommitted;
        var transaction = await db.Database.BeginTransactionAsync(isolation, cancellationToken);
        try
        {
            foreach (var profileId in members)
                if (!await ProfileMutationLock.AcquireAsync(db, profileId, cancellationToken))
                    throw new UnauthorizedAccessException("A workspace member profile no longer exists.");
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }
}
