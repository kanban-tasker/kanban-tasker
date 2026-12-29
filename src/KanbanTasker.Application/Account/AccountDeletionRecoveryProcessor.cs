using System.Globalization;
using System.Security.Cryptography;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Application.Workers;

namespace KanbanTasker.Application.Account;

/// <summary>Executes one fenced stage. A restarted attempt never exchanges an uncertain Apple code again.</summary>
public sealed class AccountDeletionRecoveryProcessor(
    IAccountDeletionOperationRepository operations,
    IAccountDeletionPayloadProtector payloads,
    IAccountDeletionBillingGateway billing,
    IAccountDeletionLocalWorkflow local,
    IDurableAppleTokenRevocationService apple,
    AccountDeletionAccountingRecovery accounting,
    IAccountDeletionPayloadCleanup? cleanup = null,
    IWorkerShutdown? shutdown = null)
{
    public async Task RecoverDueAsync(CancellationToken cancellationToken)
    {
        using var claims = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown?.StoppingToken ?? default);
        if (cleanup is null) throw new InvalidOperationException("Account deletion payload expiry cleanup must be configured.");
        await cleanup.ClearExpiredAsync(100, claims.Token);
        var due = await operations.FindDueAsync(25, claims.Token);
        foreach (var id in due)
        {
            if (claims.IsCancellationRequested) break;
            // Continue ready stages without paying a polling interval per stage.
            // Every stage still reacquires its durable fence; future retry times stop this loop.
            for (var step = 0; step < 8 && !claims.IsCancellationRequested; step++)
                if (!await RecoverAsync(id, cancellationToken)) break;
        }
    }

    public async Task<bool> RecoverAsync(long operationId, CancellationToken cancellationToken)
    {
        using var claims = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown?.StoppingToken ?? default);
        var operation = await operations.TryClaimAsync(operationId, claims.Token);
        if (operation is null) return false;

        await ProcessOwnedAsync(operation, cancellationToken);
        return true;
    }

    public async Task ProcessOwnedAsync(AccountDeletionOperationEntity operation, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        await using var lease = new AccountDeletionRecoveryLease(operations, operation, deadline.Token);
        try
        {
            // The write predicate, not this snapshot, remains the authority on ownership and expiry.
            if (!await operations.RenewAsync(operation.Id, operation.AttemptToken, lease.Token)) return;
            if (operation.AttemptCount > 100)
            {
                await AttentionAsync(operation, "account_deletion_reconciliation_required", lease.Token);
                return;
            }
            await ProcessStageAsync(operation, lease.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (AccountDeletionOwnershipLostException)
        {
            // Another attempt owns any remaining work. Never undo its effects.
        }
        catch (Exception exception) when (exception is CryptographicException or InvalidDataException)
        {
            await FinishAttemptAsync(operation, attention: true, "account_deletion_reconciliation_required");
        }
        catch (Exception)
        {
            // No provider exception text or private recovery material is persisted.
            await FinishAttemptAsync(operation, attention: false, "account_deletion_dependency_unavailable");
        }
    }

    private async Task ProcessStageAsync(AccountDeletionOperationEntity operation, CancellationToken cancellationToken)
    {
        if (operation.Stage == "billing_confirmation_pending")
        {
            await ConfirmBillingAsync(operation, cancellationToken);
            return;
        }
        if (operation.Stage == "apple_exchange_uncertain")
        {
            await AttentionAsync(operation, "account_deletion_apple_reauthorization_required", cancellationToken);
            return;
        }

        var payload = payloads.Unprotect(operation.UserProfileId, operation.ProtectedPayload);
        switch (operation.Stage)
        {
            case "billing_pending":
                await PrepareBillingAsync(operation, payload, cancellationToken);
                break;
            case "apple_exchange_pending":
                await ExchangeAppleAsync(operation, payload, cancellationToken);
                break;
            case "apple_revocation_pending":
                await RevokeAppleAsync(operation, payload, cancellationToken);
                break;
            case "local_deletion_pending":
                await CompleteLocalAsync(operation, payload, cancellationToken);
                break;
            default:
                throw new InvalidDataException("Unknown account deletion recovery stage.");
        }
    }

    private async Task PrepareBillingAsync(AccountDeletionOperationEntity operation,
        AccountDeletionRecoveryPayload payload, CancellationToken cancellationToken)
    {
        if (!await AccountingReadyAsync(operation, cancellationToken)) return;
        if (payload.BillingWasEnabled)
        {
            RequireBilling();
            if (string.IsNullOrWhiteSpace(operation.BillingRequestId))
                throw new InvalidDataException("Billing admission recovery identity is unavailable.");
            var result = operation.BillingOperationId.Length == 0
                ? await billing.BeginDeletionAsync(operation.UserProfileId, operation.BillingRequestId, cancellationToken)
                : await billing.ReadDeletionAsync(operation.UserProfileId, operation.BillingOperationId, false, cancellationToken);
            RequireOwned(await operations.BindBillingOperationAsync(operation.Id, operation.AttemptToken,
                result.OperationId, cancellationToken));
            if (!await BillingReadyAsync(operation, result, cancellationToken)) return;
        }
        else if (operation.BillingOperationId.Length != 0)
        {
            throw new InvalidDataException("Disabled Billing recovery has a provider operation.");
        }

        var next = payload.AppleAuthorization is not null ? AccountDeletionStage.AppleExchangePending
            : payload.AppleToken is not null ? AccountDeletionStage.AppleRevocationPending : AccountDeletionStage.LocalDeletionPending;
        RequireOwned(await operations.AdvanceAsync(operation.Id, operation.AttemptToken,
            AccountDeletionStage.BillingPending, next, null, cancellationToken));
        await DeferAsync(operation, TimeSpan.Zero, string.Empty, cancellationToken);
    }

    private async Task ExchangeAppleAsync(AccountDeletionOperationEntity operation,
        AccountDeletionRecoveryPayload payload, CancellationToken cancellationToken)
    {
        var authorization = payload.AppleAuthorization
            ?? throw new InvalidDataException("Apple deletion authorization is missing.");
        // Persist the no-replay boundary before contacting Apple; discard the one-use code at that boundary.
        var cleared = payload with { AppleAuthorization = null };
        RequireOwned(await operations.AdvanceAsync(operation.Id, operation.AttemptToken,
            AccountDeletionStage.AppleExchangePending, AccountDeletionStage.AppleExchangeUncertain,
            payloads.Protect(operation.UserProfileId, cleared), cancellationToken));
        var token = await apple.PrepareRevocationAsync(authorization, cancellationToken);
        if (token is null)
        {
            await AttentionAsync(operation, "account_deletion_apple_reauthorization_required", cancellationToken);
            return;
        }
        RequireOwned(await operations.AdvanceAsync(operation.Id, operation.AttemptToken,
            AccountDeletionStage.AppleExchangeUncertain, AccountDeletionStage.BillingPending,
            payloads.Protect(operation.UserProfileId, cleared with { AppleToken = token }), cancellationToken));
        await DeferAsync(operation, TimeSpan.Zero, string.Empty, cancellationToken);
    }

    private async Task RevokeAppleAsync(AccountDeletionOperationEntity operation,
        AccountDeletionRecoveryPayload payload, CancellationToken cancellationToken)
    {
        var token = payload.AppleToken ?? throw new InvalidDataException("Apple revocation recovery token is missing.");
        if (!await apple.RevokePreparedTokenAsync(token, cancellationToken))
        {
            await DeferAsync(operation, TimeSpan.FromMinutes(1), "account_deletion_dependency_unavailable", cancellationToken);
            return;
        }
        RequireOwned(await operations.AdvanceAsync(operation.Id, operation.AttemptToken,
            AccountDeletionStage.AppleRevocationPending, AccountDeletionStage.LocalDeletionPending,
            payloads.Protect(operation.UserProfileId, payload with { AppleToken = null }), cancellationToken));
        await DeferAsync(operation, TimeSpan.Zero, string.Empty, cancellationToken);
    }

    private async Task CompleteLocalAsync(AccountDeletionOperationEntity operation,
        AccountDeletionRecoveryPayload payload, CancellationToken cancellationToken)
    {
        if (!await AccountingReadyAsync(operation, cancellationToken)) return;
        BillingAccountDeletionResultDto result;
        if (payload.BillingWasEnabled)
        {
            RequireBilling();
            if (operation.BillingOperationId.Length == 0)
                throw new InvalidDataException("Billing operation is missing before local deletion.");
            var provider = await billing.ReadDeletionAsync(operation.UserProfileId, operation.BillingOperationId, true, cancellationToken);
            if (!await BillingReadyAsync(operation, provider, cancellationToken)) return;
            result = provider.ResultDetails ?? throw new InvalidDataException("Billing deletion details are missing.");
        }
        else
        {
            if (operation.BillingOperationId.Length != 0)
                throw new InvalidDataException("Disabled Billing recovery has a provider operation.");
            result = new("kanban", operation.UserProfileId.ToString(CultureInfo.InvariantCulture), true, false, [], []);
        }
        await local.CompleteOwnedAsync(new(operation.Id, operation.UserProfileId, operation.AttemptToken,
            payload.RecipientEmail, payload.DisplayName, payload.BillingStatus), result, cancellationToken);
    }

    private async Task ConfirmBillingAsync(AccountDeletionOperationEntity operation, CancellationToken cancellationToken)
    {
        // The local transaction erased private payloads. Only the immutable canonical identity remains.
        if (operation.BillingOperationId.Length != 0)
        {
            RequireBilling();
            var result = await billing.ConfirmDeletionAsync(operation.UserProfileId, operation.BillingOperationId, cancellationToken);
            if (result.Status != AccountDeletionBillingStatus.Completed)
            {
                await BillingReadyAsync(operation, result, cancellationToken);
                if (result.Status == AccountDeletionBillingStatus.ReadyForProductConfirmation)
                    await DeferAsync(operation, TimeSpan.FromSeconds(5), string.Empty, cancellationToken);
                return;
            }
        }
        RequireOwned(await operations.AdvanceAsync(operation.Id, operation.AttemptToken,
            AccountDeletionStage.BillingConfirmationPending, AccountDeletionStage.Completed, null, cancellationToken));
    }

    private async Task<bool> BillingReadyAsync(AccountDeletionOperationEntity operation,
        AccountDeletionBillingOperation result, CancellationToken cancellationToken)
    {
        if (result.Status is AccountDeletionBillingStatus.ReadyForProductConfirmation or AccountDeletionBillingStatus.Completed)
            return true;
        if (result.Status == AccountDeletionBillingStatus.Attention)
            await AttentionAsync(operation, "account_deletion_billing_attention_required", cancellationToken);
        else
            await DeferAsync(operation, TimeSpan.FromSeconds(5), string.Empty, cancellationToken);
        return false;
    }

    private async Task<bool> AccountingReadyAsync(AccountDeletionOperationEntity operation, CancellationToken cancellationToken)
    {
        var status = await accounting.CheckAsync(operation.UserProfileId, cancellationToken);
        if (status == AccountDeletionAccountingStatus.Ready) return true;
        if (status == AccountDeletionAccountingStatus.ReviewRequired)
            await AttentionAsync(operation, "account_deletion_billing_reconciliation_required", cancellationToken);
        else await DeferAsync(operation, TimeSpan.FromSeconds(10), "account_deletion_accounting_pending", cancellationToken);
        return false;
    }

    private void RequireBilling()
    {
        if (!billing.IsEnabled) throw new InvalidOperationException("Accepted Billing deletion requires its configured dependency.");
    }

    private Task<bool> AttentionAsync(AccountDeletionOperationEntity operation, string code, CancellationToken cancellationToken) =>
        operations.RequireAttentionAsync(operation.Id, operation.AttemptToken, code, cancellationToken);

    private Task<bool> DeferAsync(AccountDeletionOperationEntity operation, TimeSpan delay, string code, CancellationToken cancellationToken) =>
        operations.DeferAsync(operation.Id, operation.AttemptToken, delay, code, cancellationToken);

    private async Task FinishAttemptAsync(AccountDeletionOperationEntity operation, bool attention, string code)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            if (attention) await AttentionAsync(operation, code, timeout.Token);
            else await DeferAsync(operation, TimeSpan.FromMinutes(1), code, timeout.Token);
        }
        catch
        {
            // The durable lease/expiry permits recovery when persistence becomes available again.
        }
    }

    private static void RequireOwned(bool changed)
    {
        if (!changed) throw new AccountDeletionOwnershipLostException();
    }
}
