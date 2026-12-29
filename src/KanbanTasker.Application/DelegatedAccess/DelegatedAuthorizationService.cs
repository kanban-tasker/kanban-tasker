namespace KanbanTasker.Application.DelegatedAccess;

public sealed class DelegatedAuthorizationService(
    IDelegatedGrantReader grantReader,
    IDelegatedEnvironmentPolicy environmentPolicy,
    TimeProvider timeProvider)
{
    public async Task<DelegatedGrantSnapshot> AuthorizeAsync(
        DelegatedExecutionContext context,
        string requiredScope,
        int? workspaceId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!DelegatedScopes.All.Contains(requiredScope) || !context.Scopes.Contains(requiredScope))
        {
            throw new DelegatedAccessDeniedException();
        }

        var grant = await AuthorizeConnectionAsync(context, cancellationToken);

        if (!grant.Scopes.Contains(requiredScope) ||
            (workspaceId is { } id && (id <= 0 || !grant.AccessibleWorkspaceIds.Contains(id))))
        {
            throw new DelegatedAccessDeniedException();
        }

        return grant;
    }

    public async Task<DelegatedGrantSnapshot> AuthorizeConnectionAsync(
        DelegatedExecutionContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        var grant = await grantReader.ReadAsync(context.GrantId, cancellationToken);

        if (grant is null || !MatchesIdentity(grant, context) || !IsCurrent(grant) ||
            grant.AccessibleWorkspaceIds.Count == 0)
        {
            throw new DelegatedAccessDeniedException();
        }

        if (!context.Scopes.Any(scope => DelegatedScopes.All.Contains(scope) && grant.Scopes.Contains(scope)))
        {
            throw new DelegatedAccessDeniedException();
        }

        await environmentPolicy.EnsureAllowedAsync(context.UserProfileId, cancellationToken);

        return grant;
    }

    private static bool MatchesIdentity(DelegatedGrantSnapshot grant, DelegatedExecutionContext context)
    {
        return grant.Id == context.GrantId &&
               grant.UserProfileId == context.UserProfileId &&
               string.Equals(grant.ClientId, context.ClientId, StringComparison.Ordinal) &&
               string.Equals(grant.Resource, context.Resource, StringComparison.Ordinal);
    }

    private bool IsCurrent(DelegatedGrantSnapshot grant)
    {
        var now = timeProvider.GetUtcNow();

        return grant.IsActive && grant.IsAccountActive && grant.IsClientActive &&
               grant.AbsoluteExpiresAt > now && grant.InactivityExpiresAt > now;
    }
}
