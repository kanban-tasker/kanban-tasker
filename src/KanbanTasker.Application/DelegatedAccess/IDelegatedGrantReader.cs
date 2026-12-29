using System.Collections.Immutable;

namespace KanbanTasker.Application.DelegatedAccess;

public interface IDelegatedGrantReader
{
    /// <summary>
    /// Reads authoritative grant and current account/membership state without a positive cache.
    /// Missing or inactive framework authorization entries cannot yield an active grant.
    /// The host separately validates the access token and its framework token entry.
    /// </summary>
    Task<DelegatedGrantSnapshot?> ReadAsync(
        string grantId,
        CancellationToken cancellationToken);
}

public sealed record DelegatedGrantSnapshot(
    string Id,
    int UserProfileId,
    string ClientId,
    string Resource,
    ImmutableHashSet<string> Scopes,
    ImmutableHashSet<int> AccessibleWorkspaceIds,
    DateTimeOffset AbsoluteExpiresAt,
    DateTimeOffset InactivityExpiresAt,
    bool IsActive,
    bool IsAccountActive,
    bool IsClientActive)
{
    // Fail closed for readers that do not supply the authoritative write switch.
    public bool WritesEnabled { get; init; }
}
