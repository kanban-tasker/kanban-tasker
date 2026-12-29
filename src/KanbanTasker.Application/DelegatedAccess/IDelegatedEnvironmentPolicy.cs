namespace KanbanTasker.Application.DelegatedAccess;

public interface IDelegatedEnvironmentPolicy
{
    /// <summary>Checks current beta invitation and verified-profile environment access.</summary>
    Task EnsureAllowedAsync(int userProfileId, CancellationToken cancellationToken);
}
