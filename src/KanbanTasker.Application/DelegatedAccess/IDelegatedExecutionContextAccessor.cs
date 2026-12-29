namespace KanbanTasker.Application.DelegatedAccess;

public interface IDelegatedExecutionContextAccessor
{
    /// <summary>Returns this request's validated authority, or throws without first-party fallback.</summary>
    DelegatedExecutionContext GetRequiredContext();
}
