namespace KanbanTasker.Shared.Services;

public enum BackendAvailabilityState
{
    Available,
    Unavailable,
    Misconfigured
}

public sealed record BackendAvailabilitySnapshot(
    BackendAvailabilityState State,
    string BackendUrl,
    string Message)
{
    public bool IsAvailable => State == BackendAvailabilityState.Available;
}
