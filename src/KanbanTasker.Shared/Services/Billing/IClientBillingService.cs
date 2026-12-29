using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;

namespace KanbanTasker.Shared.Services;

public sealed record ClientBillingAccountContext(int? AccountId, long AuthenticationGeneration);

public interface IClientBillingService
{
    bool IsCloudMode { get; }

    Task<ClientBillingSnapshot> RefreshAsync(CancellationToken cancellationToken = default);

    Task<ClientBillingSnapshot> RefreshAsync(bool forceRefresh, CancellationToken cancellationToken = default);

    Task<ClientBillingSnapshot> RefreshCloudAsync(bool forceRefresh = true, CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null);

    Task<BillingUsageQuoteResponseDto> QuoteAiChatAsync(
        IReadOnlyList<ClientAiChatMessage> messages,
        string? workspaceId = null,
        string? boardId = null,
        bool allowDestructiveActions = false,
        CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null);

    Task<string> StartCheckoutAsync(
        BillingPlanOption plan,
        BillingCheckoutReturnTarget returnTarget = BillingCheckoutReturnTarget.Settings,
        CancellationToken cancellationToken = default,
        ClientBillingAccountContext? account = null);

    Task<BillingCheckoutFinalizeResponseDto> FinalizeCheckoutAsync(
        string provider,
        string providerSessionId,
        CancellationToken cancellationToken = default,
        ClientBillingAccountContext? account = null);

    Task<BillingLifecycleSyncResponseDto?> SyncLifecycleAsync(CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null);

    Task<string> OpenPortalAsync(CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null);

    string GetCheckoutSuccessUrl(BillingCheckoutReturnTarget returnTarget = BillingCheckoutReturnTarget.Settings);

    string GetCheckoutCancelUrl(BillingCheckoutReturnTarget returnTarget = BillingCheckoutReturnTarget.Settings);

    string GetPortalReturnUrl();
}
