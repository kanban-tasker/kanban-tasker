using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Mcp;

public sealed class McpWorkspaceMembershipReader(McpDbContext db)
{
    public Task<McpWorkspaceChoice[]> ReadPageAsync(int profileId, int afterWorkspaceId, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(profileId);
        ArgumentOutOfRangeException.ThrowIfNegative(afterWorkspaceId);

        return db.Database.SqlQuery<McpWorkspaceChoice>($"""
            SELECT w."Id", w."Name"
            FROM public."WorkspaceMembers" wm
            JOIN public."Workspaces" w ON w."Id" = wm."WorkspaceId"
            JOIN public."UserProfiles" p ON p."Id" = wm."UserProfileId"
            WHERE wm."UserProfileId" = {profileId} AND wm."Role" IN ('Owner', 'Member')
                AND w."Id" > {afterWorkspaceId} AND p."DeletionRequestedAt" IS NULL
                AND w."ArchivedAt" IS NULL AND w."DeletionToken" IS NULL AND w."DeletionStartedAt" IS NULL
            ORDER BY w."Id"
            LIMIT 26
            """).ToArrayAsync(cancellationToken);
    }

    public Task<McpWorkspaceChoice[]> ReadAccessibleActiveAsync(int profileId, int[] workspaceIds, CancellationToken cancellationToken)
        => ReadAccessibleAsync(profileId, workspaceIds, 100, cancellationToken);

    // A connection page has at most 25 grants with up to 100 selections each.
    public Task<McpWorkspaceChoice[]> ReadConnectionPageNamesAsync(int profileId, int[] workspaceIds, CancellationToken cancellationToken)
        => ReadAccessibleAsync(profileId, workspaceIds, 25 * 100, cancellationToken);

    private async Task<McpWorkspaceChoice[]> ReadAccessibleAsync(int profileId, int[] workspaceIds, int maximum, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(profileId);
        if (workspaceIds.Length == 0 || workspaceIds.Length > maximum)
        {
            return [];
        }

        return await db.Database.SqlQuery<McpWorkspaceChoice>($"""
            SELECT w."Id", w."Name"
            FROM public."WorkspaceMembers" wm
            JOIN public."Workspaces" w ON w."Id" = wm."WorkspaceId"
            JOIN public."UserProfiles" p ON p."Id" = wm."UserProfileId"
            WHERE wm."UserProfileId" = {profileId} AND wm."Role" IN ('Owner', 'Member')
                AND wm."WorkspaceId" = ANY ({workspaceIds})
                AND p."DeletionRequestedAt" IS NULL
                AND w."ArchivedAt" IS NULL AND w."DeletionToken" IS NULL AND w."DeletionStartedAt" IS NULL
            ORDER BY w."Id"
            """).ToArrayAsync(cancellationToken);
    }
}

public sealed record McpWorkspaceChoice(int Id, string Name);
