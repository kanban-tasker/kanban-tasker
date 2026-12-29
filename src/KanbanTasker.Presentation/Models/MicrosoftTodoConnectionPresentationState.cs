namespace KanbanTasker.Presentation.Models;

public enum MicrosoftTodoConnectionPresentationState
{
    Checking,
    ServiceUnavailable,
    Connected,
    ConnectionRequired,
    KanbanSignInRequired,
    PlanRequired,
    AccessLocked
}
