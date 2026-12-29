using KanbanTasker.DataAccess.Entities;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IAccountDeletionOperationRepository
{
    Task<AccountDeletionOperationEntity?> FindForAccountAsync(int accountId, CancellationToken cancellationToken);
    Task<AccountDeletionAcceptance> AcceptAsync(AccountDeletionAcceptanceRequest request, CancellationToken cancellationToken);
    Task<bool> AcknowledgeReceiptAsync(long id, int accountId, CancellationToken cancellationToken);
    Task<IReadOnlyList<long>> FindDueAsync(int limit, CancellationToken cancellationToken);
    Task<AccountDeletionOperationEntity?> TryClaimAsync(long id, CancellationToken cancellationToken);
    Task<bool> RenewAsync(long id, string attemptToken, CancellationToken cancellationToken);
    Task<bool> BindBillingOperationAsync(long id, string attemptToken, string billingOperationId, CancellationToken cancellationToken);
    Task<bool> AdvanceAsync(long id, string attemptToken, AccountDeletionStage expectedStage,
        AccountDeletionStage nextStage, string? protectedPayload, CancellationToken cancellationToken);
    Task<bool> DeferAsync(long id, string attemptToken, TimeSpan delay, string failureCode, CancellationToken cancellationToken);
    Task<bool> RequireAttentionAsync(long id, string attemptToken, string failureCode, CancellationToken cancellationToken);
    Task<bool> ResumeAppleAsync(long id, int accountId, AccountDeletionGrantClaim? grant,
        string protectedPayload, CancellationToken cancellationToken,
        IReadOnlyList<AccountDeletionAppleIdentity>? expectedAppleIdentities = null);
}

public sealed record AccountDeletionGrantClaim(long GrantId, int UserSessionId, string SessionKey);

public sealed record AccountDeletionAcceptanceRequest(
    int AccountId, string ProtectedPayload, TimeSpan PayloadLifetime, string AttemptToken,
    AccountDeletionGrantClaim? AppleGrant = null,
    AccountDeletionStage InitialStage = AccountDeletionStage.BillingPending,
    IReadOnlyList<AccountDeletionAppleIdentity>? ExpectedAppleIdentities = null,
    bool RequireReceiptAcknowledgement = false,
    AccountDeletionAuditContext? AuditContext = null);

public sealed record AccountDeletionAuditContext(
    string ClientKind, string DeviceName, string IpAddressHash, string UserAgentHash);

public sealed record AccountDeletionAcceptance(AccountDeletionOperationEntity Operation, bool Accepted);

public enum AccountDeletionStage
{
    BillingPending,
    AppleExchangePending,
    AppleExchangeUncertain,
    AppleRevocationPending,
    LocalDeletionPending,
    BillingConfirmationPending,
    Completed
}
