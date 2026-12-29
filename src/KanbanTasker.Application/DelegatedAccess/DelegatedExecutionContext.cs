using System.Collections.Frozen;

namespace KanbanTasker.Application.DelegatedAccess;

/// <summary>
/// Request authority supplied only by the host after delegated token validation.
/// It is not a tool input, a first-party session, or a substitute for live grant checks.
/// </summary>
public sealed class DelegatedExecutionContext
{
    public DelegatedExecutionContext(
        int userProfileId,
        string clientId,
        string grantId,
        string resource,
        IEnumerable<string> scopes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userProfileId);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(grantId);
        ArgumentException.ThrowIfNullOrWhiteSpace(resource);
        ArgumentNullException.ThrowIfNull(scopes);

        UserProfileId = userProfileId;
        ClientId = clientId;
        GrantId = grantId;
        Resource = resource;
        Scopes = scopes.ToFrozenSet(StringComparer.Ordinal);
    }

    public int UserProfileId { get; }
    public string ClientId { get; }
    public string GrantId { get; }
    public string Resource { get; }
    public FrozenSet<string> Scopes { get; }
}
