using System.Globalization;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Identity;

namespace KanbanTasker.Application.DelegatedAccess;

public sealed record DelegatedWorkspace(int Id, string Name);
public sealed record DelegatedWorkspacePage(IReadOnlyList<DelegatedWorkspace> Items, string? NextCursor);

public interface IDelegatedWorkspaceQueries
{
    Task<DelegatedWorkspacePage> ListAsync(DelegatedExecutionContext context, int pageSize, string? cursor,
        CancellationToken cancellationToken);
}

public sealed class DelegatedWorkspaceQueries(
    DelegatedAuthorizationService authorization,
    IDelegatedWorkspaceMembership membership,
    ICurrentUserAccessor currentUser,
    IBillingFeatureGate billing,
    IUserActivityTracker activity,
    DelegatedReadPaging paging) : IDelegatedWorkspaceQueries
{
    public async Task<DelegatedWorkspacePage> ListAsync(DelegatedExecutionContext context, int pageSize, string? cursor,
        CancellationToken cancellationToken)
    {
        var grant = await authorization.AuthorizeAsync(context, DelegatedScopes.Read, null, cancellationToken);
        var page = paging.Read(context, "workspaces", 0, string.Empty, pageSize, cursor);
        var ids = grant.AccessibleWorkspaceIds.Where(id => id > page.AfterId).Order().Take(pageSize + 1).ToArray();
        if (ids.Length == 0) return new DelegatedWorkspacePage([], null);
        if (currentUser.GetCurrentUser().UserProfileId != context.UserProfileId)
        {
            throw new DelegatedAccessDeniedException();
        }

        var requested = ids.Take(pageSize).ToArray();
        var items = await membership.ReadAccessibleActiveAsync(context.UserProfileId, requested, cancellationToken);
        if (!items.Select(item => item.Id).SequenceEqual(requested))
        {
            throw new DelegatedAccessDeniedException();
        }

        await activity.RecordSeenAsync(context.UserProfileId, cancellationToken);
        await billing.EnsureWorkspaceAccessAllowedAsync(context.UserProfileId.ToString(CultureInfo.InvariantCulture), cancellationToken);

        return new DelegatedWorkspacePage(items, ids.Length > items.Count ? paging.Next(page, items[^1].Id) : null);
    }
}
