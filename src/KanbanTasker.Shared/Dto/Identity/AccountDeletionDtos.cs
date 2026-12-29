namespace KanbanTasker.Shared.Dto;

public sealed record AccountDeletionSummaryDto(
    bool CanDelete,
    string ConfirmationText,
    int LinkedIdentityCount,
    int ConnectedMicrosoftTodoCount,
    int WorkspaceCount,
    int SoleMemberWorkspaceCount,
    int SharedWorkspaceCount,
    int BoardCount,
    int TaskCount,
    int ListCount,
    string? BillingProvider,
    string? BillingManagementMode,
    string? BillingSubscriptionStatus,
    bool BillingCanCancelSubscription,
    bool BillingRequiresExternalSubscriptionManagement,
    string? ExternalSubscriptionManagementMessage,
    IReadOnlyList<string> DeletedData,
    IReadOnlyList<string> RetainedData);

public sealed record AccountDeletionRequestDto(
    string Confirmation,
    string? AppleAuthorizationCode = null,
    bool? SaveLocalFirst = null,
    string? AppleAuthorizationCodeClient = null,
    string? AppleReauthorizationGrant = null);

public sealed record AccountDeletionResultDto(
    bool Deleted,
    string Message,
    BillingAccountDeletionResultDto? Billing,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string>? WarningCodes = null);

public sealed record BillingAccountDeletionRequestDto(
    string AccountId,
    string AccountType,
    string? Reason = null,
    string? RequestedBy = null);

public sealed record BillingCanceledSubscriptionDto(
    string Provider,
    string ProviderSubscriptionId,
    string Status);

public sealed record BillingAccountDeletionResultDto(
    string ProductCode,
    string AccountId,
    bool Deleted,
    bool ContactAnonymized,
    IReadOnlyList<BillingCanceledSubscriptionDto> CanceledSubscriptions,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string>? WarningCodes = null);
