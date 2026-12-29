using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public static class AdminAuditPersistence
{
    public static void Add(KanbanDbContext db, IAdminAuditContext? context, string action, long? targetId = null, AppAnnouncementEntity? announcement = null, string outcome = "succeeded")
    {
        var actor = context?.Current;
        if (actor is null)
            return;
        db.Add(new AdminAuditEventEntity
        {
            TenantId = actor.TenantId,
            ActorObjectId = actor.ObjectId,
            Action = action,
            Outcome = outcome,
            TargetId = targetId,
            Announcement = announcement,
            OccurredAt = DateTimeOffset.UtcNow,
            CorrelationId = actor.CorrelationId
        });
    }
}
