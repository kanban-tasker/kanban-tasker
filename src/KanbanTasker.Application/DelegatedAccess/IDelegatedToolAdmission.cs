namespace KanbanTasker.Application.DelegatedAccess;

public interface IDelegatedToolAdmission
{
    Task<IDelegatedToolLease> AcquireAsync(DelegatedExecutionContext context, string tool, CancellationToken cancellationToken);
}

public interface IDelegatedToolLease : IAsyncDisposable
{
    CancellationToken CancellationToken { get; }
}

public enum DelegatedCapacityKind
{
    ConcurrencyLimit,
    RateLimit,
    DependencyUnavailable
}

public sealed class DelegatedCapacityException : Exception
{
    public DelegatedCapacityException(bool unavailable)
        : this(unavailable ? DelegatedCapacityKind.DependencyUnavailable : DelegatedCapacityKind.ConcurrencyLimit)
    {
    }

    public DelegatedCapacityException(DelegatedCapacityKind kind, TimeSpan? retryAfter = null)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        Kind = kind;
        RetryAfterMilliseconds = (int)Math.Clamp(Math.Ceiling((retryAfter ?? TimeSpan.FromSeconds(1)).TotalMilliseconds), 1, 60000);
    }

    public DelegatedCapacityKind Kind { get; }
    public int RetryAfterMilliseconds { get; }
    public bool Unavailable => Kind == DelegatedCapacityKind.DependencyUnavailable;
}
