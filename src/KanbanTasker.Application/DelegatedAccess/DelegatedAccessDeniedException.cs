namespace KanbanTasker.Application.DelegatedAccess;

public sealed class DelegatedAccessDeniedException : UnauthorizedAccessException
{
    public DelegatedAccessDeniedException()
        : base("This connection does not have access to the requested operation.")
    {
    }
}
