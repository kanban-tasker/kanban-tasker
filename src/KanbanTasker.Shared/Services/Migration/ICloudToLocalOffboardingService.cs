namespace KanbanTasker.Shared.Services;

public sealed record CloudOffboardingAccountContext(int AccountId, long AuthenticationGeneration);
public sealed record CloudOffboardingRecovery(string ConfirmationToken, bool CanRepair, int WorkspaceCount, string Message);

public interface ICloudToLocalOffboardingService
{
    CloudOffboardingRecovery? GetLocalRecovery();
    Task<string> RepairLocalRecoveryAsync(string confirmationToken, CancellationToken cancellationToken = default);
    Task<LocalCloudMigrationResult> SaveCloudWorkspacesLocallyAsync(CancellationToken cancellationToken = default, CloudOffboardingAccountContext? account = null);
}
