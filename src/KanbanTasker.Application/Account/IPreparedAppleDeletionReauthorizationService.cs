namespace KanbanTasker.Application.Account;

/// <summary>Reads verified authorization; durable acceptance consumes its grant atomically.</summary>
public interface IPreparedAppleDeletionReauthorizationService
{
    Task<PreparedAppleDeletionAuthorization> PrepareAsync(
        int userProfileId, string sessionKey, string handle, CancellationToken cancellationToken = default);
}

public sealed record PreparedAppleDeletionAuthorization(
    AppleDeletionAuthorization Authorization, long GrantId, int UserSessionId, string SessionKey);
