using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

/// <summary>
/// Preserves nullable-reference deletion behavior for SQL Server's forbidden multiple-cascade paths.
/// Called inside the same transaction as SaveChanges; bulk deletes must prepare their references explicitly.
/// </summary>
internal static class SqlServerDeleteReferences
{
    public static bool RequiresPreparation(KanbanDbContext db) => db.ChangeTracker.Entries().Any(entry =>
        entry.State == EntityState.Deleted &&
        entry.Entity is UserIdentityEntity or UserProfileEntity or BoardEntity or NotificationPushEndpointEntity);

    public static void Prepare(KanbanDbContext db)
    {
        var targets = Capture(db);
        if (targets.IdentityIds.Length > 0)
        {
            db.UserSessions.Where(row => targets.IdentityIds.Contains(row.UserIdentityId!.Value))
                .ExecuteUpdate(update => update.SetProperty(row => row.UserIdentityId, (int?)null));
            db.AuthLoginCodes.Where(row => targets.IdentityIds.Contains(row.UserIdentityId!.Value))
                .ExecuteUpdate(update => update.SetProperty(row => row.UserIdentityId, (int?)null));
        }

        if (targets.BoardIds.Length > 0)
        {
            db.AiConversations.Where(row => targets.BoardIds.Contains(row.BoardId!.Value))
                .ExecuteUpdate(update => update.SetProperty(row => row.BoardId, (int?)null));
        }

        if (targets.ProfileIds.Length > 0)
        {
            db.AppAnnouncements.Where(row => targets.ProfileIds.Contains(row.CreatedByUserProfileId!.Value))
                .ExecuteUpdate(update => update.SetProperty(row => row.CreatedByUserProfileId, (int?)null));
        }

        if (targets.EndpointIds.Length > 0 || targets.ProfileIds.Length > 0)
        {
            DeliveryAttempts(db, targets)
                .ExecuteUpdate(update => update.SetProperty(row => row.PushEndpointId, (long?)null));
        }
    }

    public static async Task PrepareAsync(KanbanDbContext db, CancellationToken cancellationToken)
    {
        var targets = Capture(db);
        if (targets.IdentityIds.Length > 0)
        {
            await db.UserSessions.Where(row => targets.IdentityIds.Contains(row.UserIdentityId!.Value))
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.UserIdentityId, (int?)null), cancellationToken);
            await db.AuthLoginCodes.Where(row => targets.IdentityIds.Contains(row.UserIdentityId!.Value))
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.UserIdentityId, (int?)null), cancellationToken);
        }

        if (targets.BoardIds.Length > 0)
        {
            await db.AiConversations.Where(row => targets.BoardIds.Contains(row.BoardId!.Value))
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.BoardId, (int?)null), cancellationToken);
        }

        if (targets.ProfileIds.Length > 0)
        {
            await db.AppAnnouncements.Where(row => targets.ProfileIds.Contains(row.CreatedByUserProfileId!.Value))
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.CreatedByUserProfileId, (int?)null), cancellationToken);
        }

        if (targets.EndpointIds.Length > 0 || targets.ProfileIds.Length > 0)
        {
            await DeliveryAttempts(db, targets)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.PushEndpointId, (long?)null), cancellationToken);
        }
    }

    private static IQueryable<NotificationDeliveryAttemptEntity> DeliveryAttempts(KanbanDbContext db, Targets targets) =>
        db.NotificationDeliveryAttempts.Where(row =>
            targets.EndpointIds.Contains(row.PushEndpointId!.Value) ||
            db.NotificationPushEndpoints.Any(endpoint => endpoint.Id == row.PushEndpointId &&
                targets.ProfileIds.Contains(endpoint.UserProfileId)));

    private static Targets Capture(KanbanDbContext db) => new(
        db.ChangeTracker.Entries<UserIdentityEntity>().Where(entry => entry.State == EntityState.Deleted)
            .Select(entry => entry.Entity.Id).ToArray(),
        db.ChangeTracker.Entries<UserProfileEntity>().Where(entry => entry.State == EntityState.Deleted)
            .Select(entry => entry.Entity.Id).ToArray(),
        db.ChangeTracker.Entries<BoardEntity>().Where(entry => entry.State == EntityState.Deleted)
            .Select(entry => entry.Entity.Id).ToArray(),
        db.ChangeTracker.Entries<NotificationPushEndpointEntity>().Where(entry => entry.State == EntityState.Deleted)
            .Select(entry => entry.Entity.Id).ToArray());

    private sealed record Targets(int[] IdentityIds, int[] ProfileIds, int[] BoardIds, long[] EndpointIds);
}
