namespace KanbanTasker.Shared.Services;

public interface IExternalAuthReturnCoordinator
{
    void QueueActivationUri(Uri uri);

    Task ProcessPendingAsync(CancellationToken cancellationToken = default);

    IExternalAuthAttempt BeginAttempt(string returnUrl, ExternalAuthOperation operation, CancellationToken cancellationToken = default);

    string? ConsumeStatusMessage();
}

public enum ExternalAuthOperation
{
    SignIn,
    Link,
    IdentityReauthorization,
    AccountDeletionReauthorization
}

/// <summary>A single browser operation. Dispose on failure or completion to reject late returns.</summary>
public interface IExternalAuthAttempt : IDisposable
{
    string ReturnUrl { get; }
    Task<string> Completion { get; }
}
