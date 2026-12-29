using System.Globalization;
using KanbanTasker.Application.Email;
using KanbanTasker.Application.Security;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Account;

public sealed partial class AccountDeletionService
{
    public async Task CompleteOwnedAsync(AccountDeletionLocalRequest request,
        BillingAccountDeletionResultDto billingResult, CancellationToken cancellationToken)
    {
        if (request.OperationId < 1 || request.AccountId < 1 || !billingResult.Deleted
            || billingResult.AccountId != request.AccountId.ToString(CultureInfo.InvariantCulture)
            || request.BillingStatus is { } status && status.AccountId != billingResult.AccountId)
            throw new InvalidDataException("Deletion recovery account or Billing result does not match.");

        var counts = await GetCountsAsync(request.AccountId, cancellationToken);
        var warningCodes = NormalizeWarningCodes(billingResult.WarningCodes ?? []);
        var completedEvent = CreateDeletionSecurityEvent(request.AccountId,
            AccountSecurityEventNames.AccountDeletionCompleted, AccountSecurityEventNames.ResultSuccess,
            request.RecipientEmail, AccountSecurityRequestContext.Empty,
            $"account_deletion:{request.AccountId}:{request.OperationId}:completed",
            BuildDeletionMetadata("completed", counts, request.BillingStatus, billingResult, warningCodes));
        var email = new TransactionalEmailRequest(TransactionalEmailTemplate.AccountDeleted,
            request.RecipientEmail, request.DisplayName, request.AccountId, $"account_deleted:{request.AccountId}");
        await DeleteKanbanDataAsync(request.AccountId, counts, request.BillingStatus, billingResult,
            warningCodes, billingResult.Warnings.Count, completedEvent, email, cancellationToken, request);
    }
}
