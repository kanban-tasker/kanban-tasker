using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.DataAccess.Queries;

public static class AccountDeletionStages
{
    public static string Name(AccountDeletionStage stage) => stage switch
    {
        AccountDeletionStage.BillingPending => "billing_pending",
        AccountDeletionStage.AppleExchangePending => "apple_exchange_pending",
        AccountDeletionStage.AppleExchangeUncertain => "apple_exchange_uncertain",
        AccountDeletionStage.AppleRevocationPending => "apple_revocation_pending",
        AccountDeletionStage.LocalDeletionPending => "local_deletion_pending",
        AccountDeletionStage.BillingConfirmationPending => "billing_confirmation_pending",
        AccountDeletionStage.Completed => "completed",
        _ => throw new ArgumentOutOfRangeException(nameof(stage))
    };

    public static void ValidateAdvance(AccountDeletionStage current, AccountDeletionStage next)
    {
        var allowed = (current, next) switch
        {
            (AccountDeletionStage.BillingPending, AccountDeletionStage.AppleExchangePending or AccountDeletionStage.AppleRevocationPending or AccountDeletionStage.LocalDeletionPending) => true,
            (AccountDeletionStage.AppleExchangePending, AccountDeletionStage.AppleExchangeUncertain) => true,
            (AccountDeletionStage.AppleExchangeUncertain, AccountDeletionStage.BillingPending or AccountDeletionStage.AppleRevocationPending) => true,
            (AccountDeletionStage.AppleRevocationPending, AccountDeletionStage.LocalDeletionPending) => true,
            (AccountDeletionStage.BillingConfirmationPending, AccountDeletionStage.Completed) => true,
            _ => false
        };
        // Local deletion -> confirmation is reserved for the profile/tombstone transaction.
        if (!allowed) throw new ArgumentException("The account deletion stage transition is not permitted.");
    }
}
