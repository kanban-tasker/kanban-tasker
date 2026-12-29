using KanbanTasker.Application.Identity;
using KanbanTasker.DataAccess;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Application.Workspaces;

public sealed class WorkspaceOwnerAuthorizationService(
    ICurrentUserAccessor currentUserAccessor) : IWorkspaceOwnerAuthorizationService
{
    public async Task<WorkspaceOwnerAuthorization> AuthorizeAsync(
        KanbanDbContext db,
        int workspaceId,
        bool includeArchived,
        CancellationToken cancellationToken = default)
    {
        var currentUser = currentUserAccessor.GetCurrentUser();
        var userProfileId = currentUser.UserProfileId ?? await db.UserProfiles.AsNoTracking()
            .Where(user => user.Provider == currentUser.Provider && user.SubjectId == currentUser.SubjectId)
            .Select(user => (int?)user.Id)
            .SingleOrDefaultAsync(cancellationToken);

        if (userProfileId is null)
        {
            throw NotFound();
        }

        var isOwner = await db.WorkspaceMembers.AsNoTracking()
            .AnyAsync(
                member => member.UserProfileId == userProfileId.Value &&
                          member.WorkspaceId == workspaceId &&
                          member.Role == "Owner" &&
                          member.Workspace != null &&
                          (includeArchived || member.Workspace.ArchivedAt == null),
                cancellationToken);
        if (!isOwner)
        {
            throw NotFound();
        }

        return new WorkspaceOwnerAuthorization(userProfileId.Value, workspaceId);
    }

    private static WorkspaceException NotFound() =>
        new(WorkspaceException.NotFound, "Workspace not found.");
}
