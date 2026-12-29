namespace KanbanTasker.Shared.Services;

public enum BackendSessionChangeReason
{
    SignedIn,
    SignedOut,
    Invalidated,
    EnvironmentAccessDenied,
    TokenRefreshed,
    IdentityChanged,
    AccountDeleted
}

public sealed class BackendSessionChangedEventArgs(BackendSessionChangeReason reason) : EventArgs
{
    public BackendSessionChangeReason Reason { get; } = reason;
}
