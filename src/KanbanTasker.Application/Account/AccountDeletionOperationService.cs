using KanbanTasker.Application.Identity;
using System.Globalization;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Account;

/// <summary>Bounded request-time progress; durable workers own all delayed recovery.</summary>
public sealed class AccountDeletionOperationService(
    AccountDeletionAdmissionService admission,
    AccountDeletionRecoveryProcessor processor,
    IAccountDeletionOperationRepository operations,
    IAccountDeletionProfileReader profiles,
    ICurrentUserAccessor currentUser,
    IAccountDeletionBillingGateway billing)
{
    public async Task<BillingAccountDeletionResultDto> ReadCompletedBillingResultAsync(
        AccountDeletionOperationEntity operation, CancellationToken cancellationToken)
    {
        if (operation.Status != "completed" || operation.Stage != "completed")
            throw new InvalidDataException("Deletion has not completed.");
        var accountId = operation.UserProfileId.ToString(CultureInfo.InvariantCulture);
        if (operation.BillingOperationId.Length == 0)
        {
            // Preserve the established Billing-disabled result without invoking a provider.
            return new("kanban_tasker", accountId, true, true, [], []);
        }

        var result = await billing.ReadDeletionAsync(operation.UserProfileId, operation.BillingOperationId,
            includeResultDetails: true, cancellationToken);
        if (result.OperationId != operation.BillingOperationId || result.Status != AccountDeletionBillingStatus.Completed
            || result.ResultDetails is not { Deleted: true } details || details.AccountId != accountId)
            throw new InvalidDataException("Completed Billing deletion result does not match this account operation.");
        return details;
    }

    public async Task<int?> ResolveAccountIdAsync(CancellationToken cancellationToken)
    {
        var caller = currentUser.GetCurrentUser();
        return caller.UserProfileId ?? (await profiles.FindAsync(null, caller.Provider,
            caller.SubjectId, cancellationToken))?.Id;
    }

    public async Task<AccountDeletionOperationEntity?> CurrentAsync(CancellationToken cancellationToken)
    {
        var accountId = await ResolveAccountIdAsync(cancellationToken);
        return accountId.HasValue
            ? await operations.FindForAccountAsync(accountId.Value, cancellationToken)
            : null;
    }

    public async Task<AccountDeletionOperationEntity> BeginAsync(AccountDeletionRequestDto request,
        CancellationToken cancellationToken)
    {
        if (request.Confirmation != "DELETE")
            throw new AccountDeletionConfirmationException();
        var current = await CurrentAsync(cancellationToken);
        if (current is not null) return current;
        return (await admission.AcceptAsync(request, cancellationToken, requireReceiptAcknowledgement: true)).Operation;
    }

    public async Task<AccountDeletionOperationEntity> BeginLegacyAsync(AccountDeletionRequestDto request,
        CancellationToken cancellationToken)
    {
        if (request.Confirmation != "DELETE")
            throw new AccountDeletionConfirmationException();

        var current = await CurrentAsync(cancellationToken);
        if (current is not null) return current;

        var accepted = await admission.AcceptAsync(request, cancellationToken);
        if (!accepted.Accepted) return accepted.Operation;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            await processor.ProcessOwnedAsync(accepted.Operation, deadline.Token);
            // Each stage obtains fresh fenced ownership. Deferred work cannot be forced early.
            for (var stage = 0; stage < 5; stage++)
            {
                if (!await processor.RecoverAsync(accepted.Operation.Id, deadline.Token)) break;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Accepted work remains durable; never translate a request deadline into success.
        }

        return await operations.FindForAccountAsync(accepted.Operation.UserProfileId, cancellationToken)
            ?? throw new InvalidDataException("Accepted deletion operation is missing.");
    }
}
