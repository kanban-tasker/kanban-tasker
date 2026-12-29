namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IRuntimeOwnershipRepository
{
    Task<bool> TryAcquireAsync(Guid ownerToken, int leaseSeconds, CancellationToken cancellationToken);

    Task<bool> RenewAsync(Guid ownerToken, int leaseSeconds, CancellationToken cancellationToken);

    Task ReleaseAsync(Guid ownerToken, CancellationToken cancellationToken);
}
