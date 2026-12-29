using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

/// <summary>Reads the signed-in account's cloud catalog without changing this device's data mode.</summary>
public interface ICloudWorkspaceDiscoveryService
{
    Task<WorkspaceCatalogLoadResult> LoadAsync(CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null);
}
