using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Queries;

namespace KanbanTasker.Api.Hosting;

/// <summary>Image-owned protocol identity, never an environment setting that can impersonate a newer binary.</summary>
public static class RuntimeProtocol
{
    // Earlier APIs can accept pre-tombstone cursors; they must not join this cutover.
    internal const int ApiVersion = 3;
    internal const int WorkerVersion = 2;

    public static Task RequireCompatibleAsync(KanbanDbContext db, RuntimeProfile profile,
        CancellationToken cancellationToken = default) => RuntimeProtocolCompatibility.RequireAsync(db,
            profile.ServesProductApi ? ApiVersion : null,
            profile.StartsWorkers ? WorkerVersion : null, cancellationToken);
}
