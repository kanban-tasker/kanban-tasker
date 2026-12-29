using System.Globalization;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

public static class WorkspaceCollectionRevisionReader
{
    public static async Task<string> ReadAsync(KanbanDbContext db, int accountId, int? workspaceId, CancellationToken cancellationToken)
    {
        var accountScope = $"account:{accountId}";
        // Check the profile in the same statement as the revision. A leftover revision
        // alone must never authorize a deleted account, even for an empty All scope.
        var account = db.CollectionRevisions.Where(row => row.Scope == accountScope &&
            db.UserProfiles.Any(profile => profile.Id == accountId));
        var workspaces = db.WorkspaceMembers.Where(member => member.UserProfileId == accountId && member.Workspace != null &&
            member.Workspace.ArchivedAt == null && member.Workspace.DeletionToken == null).Select(member => member.WorkspaceId);
        if (workspaceId.HasValue)
        {
            var scope = $"workspace:{workspaceId.Value}";
            var snapshot = await account.Select(row => new
            {
                AccountVersion = row.Revision,
                HasAccess = workspaces.Contains(workspaceId.Value),
                Revision = db.CollectionRevisions.Where(revision => revision.Scope == scope)
                    .Select(revision => (long?)revision.Revision).SingleOrDefault()
            }).SingleOrDefaultAsync(cancellationToken) ?? throw NotFound();

            if (!snapshot.HasAccess) throw NotFound();
            var revision = snapshot.Revision ?? throw Unavailable();
            return string.Create(CultureInfo.InvariantCulture, $"{snapshot.AccountVersion}:{revision}");
        }

        // Membership changes advance the account version. Within stable membership all
        // workspace revisions increase monotonically, so aggregate state is bounded.
        var revisions = from workspace in db.Workspaces
                        join revision in db.CollectionRevisions on "workspace:" + workspace.Id equals revision.Scope
                        where workspaces.Contains(workspace.Id)
                        select revision.Revision;
        // One SQL statement observes membership and revisions together without a
        // transaction spanning the page query's before-and-after version fences.
        var personalSnapshot = await account.Select(row => new
        {
            AccountVersion = row.Revision,
            Total = revisions.Sum(),
            RevisionCount = revisions.Count(),
            WorkspaceCount = workspaces.Count()
        }).SingleOrDefaultAsync(cancellationToken) ?? throw NotFound();

        if (personalSnapshot.RevisionCount != personalSnapshot.WorkspaceCount) throw Unavailable();
        return string.Create(CultureInfo.InvariantCulture,
            $"{personalSnapshot.AccountVersion}:{personalSnapshot.Total}:{personalSnapshot.RevisionCount}");
    }

    private static CollectionPageException NotFound() => new("paging_resource_not_found", "The requested collection was not found.");
    private static CollectionPageException Unavailable() => new("paging_revision_unavailable", "The collection version is unavailable.");
}
