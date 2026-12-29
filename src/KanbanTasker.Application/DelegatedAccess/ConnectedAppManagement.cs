namespace KanbanTasker.Application.DelegatedAccess;

public sealed record ConnectedAppWorkspace(int Id, string? Name);

public sealed record ConnectedApp(
    string ConnectionId,
    string ClientName,
    IReadOnlyList<string> Scopes,
    IReadOnlyList<int> WorkspaceIds,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastUsedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? DisconnectedAt,
    IReadOnlyList<ConnectedAppWorkspace> Workspaces,
    string Status);

public sealed record ConnectedAppPage(IReadOnlyList<ConnectedApp> Items, string? NextAfter);

public interface IConnectedAppStore
{
    Task<bool> IsAccountActiveAsync(int userProfileId, CancellationToken cancellationToken);
    Task<ConnectedAppPage> ReadPageAsync(int userProfileId, string after, CancellationToken cancellationToken);
    Task DisconnectAsync(int userProfileId, string connectionId, CancellationToken cancellationToken);
}

/// <summary>First-party account management, never callable through delegated tool scopes.</summary>
public sealed class ConnectedAppManagement(IConnectedAppStore store)
{
    public async Task<ConnectedAppPage> ReadPageAsync(int verifiedUserProfileId, string after, CancellationToken cancellationToken)
    {
        Validate(verifiedUserProfileId, after, allowEmpty: true);
        await EnsureInspectionAllowedAsync(verifiedUserProfileId, cancellationToken);
        return await store.ReadPageAsync(verifiedUserProfileId, after, cancellationToken);
    }

    public async Task EnsureInspectionAllowedAsync(int verifiedUserProfileId, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(verifiedUserProfileId);
        if (!await store.IsAccountActiveAsync(verifiedUserProfileId, cancellationToken))
        {
            throw new DelegatedAccessDeniedException();
        }
    }

    public Task DisconnectAsync(int verifiedUserProfileId, string connectionId, CancellationToken cancellationToken)
    {
        Validate(verifiedUserProfileId, connectionId, allowEmpty: false);
        return store.DisconnectAsync(verifiedUserProfileId, connectionId, cancellationToken);
    }

    private static void Validate(int userProfileId, string identifier, bool allowEmpty)
    {
        if (userProfileId <= 0 || identifier.Length > 100 || (!allowEmpty && identifier.Length == 0) ||
            identifier.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_'))
        {
            throw new DelegatedAccessDeniedException();
        }
    }
}
