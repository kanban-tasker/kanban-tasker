using KanbanTasker.Application.Billing;

namespace KanbanTasker.Application.Account;

public interface IAccountDeletionPayloadProtector
{
    string Protect(int accountId, AccountDeletionRecoveryPayload payload);
    AccountDeletionRecoveryPayload Unprotect(int accountId, string encryptedPayload);
}

/// <summary>Minimum private recovery material. Never log or return it; erase on local completion or original expiry.</summary>
public sealed record AccountDeletionRecoveryPayload(
    string RecipientEmail,
    string DisplayName,
    BillingStatus? BillingStatus,
    bool BillingWasEnabled,
    AppleTokenRevocationRequest? AppleAuthorization,
    AppleRevocationToken? AppleToken = null,
    int Version = 1);
