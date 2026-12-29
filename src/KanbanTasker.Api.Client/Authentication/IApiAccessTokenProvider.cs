namespace KanbanTasker.Api.Client;

public interface IApiAccessTokenProvider
{
    Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default);

    // An authentication lifetime, not the access-token refresh generation.
    long? AuthenticationGeneration => null;


    void HandleEnvironmentAccessDenied()
    {
    }

    // Keep existing implementations compatible; request-aware providers can
    // invalidate only the session that sent the rejected request.
    void HandleEnvironmentAccessDenied(string? requestAccessToken) => HandleEnvironmentAccessDenied();

    void HandleEnvironmentAccessDenied(string? requestAccessToken, long? authenticationGeneration) =>
        HandleEnvironmentAccessDenied(requestAccessToken);
}

/// <summary>Optional desktop recovery notification; it does not invalidate or refresh authentication.</summary>
public interface IAccountDeletionConflictObserver
{
    long AuthenticationGeneration { get; }
    void HandleAccountDeletionInProgress(string? requestAccessToken, long? authenticationGeneration);
}
