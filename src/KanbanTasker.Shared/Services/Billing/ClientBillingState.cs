namespace KanbanTasker.Shared.Services;

public enum ClientBillingState
{
    Loading,
    LocalOpen,
    CloudOpen,
    Required,
    Active,
    PastDue,
    EnvironmentAccessDenied,
    Unavailable
}
