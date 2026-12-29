using KanbanTasker.DataAccess;

namespace KanbanTasker.Application.Workspaces;

public sealed record WorkspaceOwnerAuthorization(int UserProfileId, int WorkspaceId);

public interface IWorkspaceOwnerAuthorizationService
{
    Task<WorkspaceOwnerAuthorization> AuthorizeAsync(
        KanbanDbContext db,
        int workspaceId,
        bool includeArchived,
        CancellationToken cancellationToken = default);
}
