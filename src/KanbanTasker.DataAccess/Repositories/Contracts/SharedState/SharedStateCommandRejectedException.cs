namespace KanbanTasker.DataAccess.Repositories.Contracts;

public enum SharedStateCommandRejection
{
    Capacity,
    Acquisition,
    LockContention,
    StatementCancellation
}

/// <summary>A confirmed no-effect rejection, distinct from an uncertain dispatched command.</summary>
public sealed class SharedStateCommandRejectedException(SharedStateCommandRejection reason)
    : InvalidOperationException("Shared-state command admission is temporarily unavailable.")
{
    public SharedStateCommandRejection Reason { get; } = reason;
}

/// <summary>Caller cancellation occurred before a dispatched operation returned a confirmed result.</summary>
public sealed class SharedStateOperationCanceledException(CancellationToken cancellationToken)
    : OperationCanceledException("The dispatched shared-state operation was cancelled without a confirmed result.", cancellationToken)
{
}
