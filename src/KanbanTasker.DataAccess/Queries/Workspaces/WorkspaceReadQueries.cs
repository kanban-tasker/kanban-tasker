using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

public static class WorkspaceReadQueries
{
    public static IQueryable<WorkspaceDetailsResolution> ResolveActiveWorkspaceDetails(
        KanbanDbContext db,
        int? userProfileId,
        string identityProvider,
        string identitySubject,
        int workspaceId)
    {
        var profiles = db.UserProfiles.AsNoTracking();
        profiles = userProfileId is { } profileId
            ? profiles.Where(profile => profile.Id == profileId)
            : profiles.Where(profile => profile.Provider == identityProvider && profile.SubjectId == identitySubject);

        return from profile in profiles
               from member in db.WorkspaceMembers.AsNoTracking()
                   .Where(member => member.UserProfileId == profile.Id &&
                                    member.WorkspaceId == workspaceId &&
                                    member.Workspace != null && member.Workspace.ArchivedAt == null)
                   .DefaultIfEmpty()
               select new WorkspaceDetailsResolution(profile.Id,
                   member == null ? null : new WorkspaceDto
                   {
                       Id = member.WorkspaceId,
                       Name = member.Workspace!.Name,
                       Description = member.Workspace.Description,
                       Slug = member.Workspace.Slug,
                       Role = member.Role,
                       CreatedAt = member.Workspace.CreatedAt,
                       ArchivedAt = member.Workspace.ArchivedAt,
                       BoardCount = db.Boards.Count(board => board.WorkspaceId == member.WorkspaceId),
                       ListCount = db.Lists.Count(list => list.WorkspaceId == member.WorkspaceId && list.ArchivedAt == null)
                   });
    }
}

public sealed record WorkspaceDetailsResolution(int UserProfileId, WorkspaceDto? Workspace);
