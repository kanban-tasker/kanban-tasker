using System.Security.Cryptography;
using System.Globalization;
using KanbanTasker.Application.Account;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Auth;

/// <summary>Translates a read-only receipt to minimal status; no recovery payload reaches transport.</summary>
public sealed class AccountDeletionStatusService(
    IAccountDeletionOperationRepository operations, AccountDeletionStatusReceiptProtector receipts,
    TimeProvider clock, IAccountDeletionOutcomeReader outcomes)
{
    public async Task<AccountDeletionOperationDto> ReadAsync(string receipt, CancellationToken cancellationToken,
        int? authenticatedAccountId = null)
    {
        var identity = receipts.Unprotect(receipt);
        if (authenticatedAccountId.HasValue && authenticatedAccountId != identity.AccountId)
            throw new CryptographicException("Deletion status receipt does not belong to this session.");
        var operation = await operations.FindForAccountAsync(identity.AccountId, cancellationToken);
        if (operation is null || operation.Id != identity.OperationId || operation.CreatedAt != identity.AcceptedAt)
            throw new CryptographicException("Deletion status receipt does not identify this operation.");
        return await IncludeOutcomeAsync(operation, Describe(operation, receipt), cancellationToken);
    }

    public Task<AccountDeletionOperationDto> IssueAsync(AccountDeletionOperationEntity operation, CancellationToken cancellationToken) =>
        IncludeOutcomeAsync(operation, Issue(operation), cancellationToken);

    private async Task<AccountDeletionOperationDto> IncludeOutcomeAsync(AccountDeletionOperationEntity operation,
        AccountDeletionOperationDto result, CancellationToken cancellationToken)
    {
        if (!result.Deleted) return result with { Warnings = [], WarningCodes = [] };
        var codes = await outcomes.ReadWarningCodesAsync(operation.UserProfileId, cancellationToken);
        return result with { WarningCodes = codes, Warnings = codes.Select(AccountDeletionWarnings.Describe).ToArray() };
    }

    public AccountDeletionOperationDto Issue(AccountDeletionOperationEntity operation)
    {
        // Issuing a fresh receipt must never renew the original recovery window.
        if (operation.CreatedAt.AddDays(7) <= clock.GetUtcNow())
        {
            return operation.Status == "completed" && operation.Stage == "completed"
                ? Describe(operation, null)
                : new("reconciliation_required", false, "account_deletion_reconciliation_required", 0,
                    null, operation.Id.ToString(CultureInfo.InvariantCulture));
        }

        return Describe(operation, receipts.Protect(operation.Id, operation.UserProfileId, operation.CreatedAt));
    }

    public async Task<AccountDeletionOperationEntity> AcknowledgeAsync(string receipt, int authenticatedAccountId,
        CancellationToken cancellationToken)
    {
        var identity = receipts.Unprotect(receipt);
        if (authenticatedAccountId != identity.AccountId)
            throw new CryptographicException("Deletion status receipt does not belong to this session.");
        var operation = await operations.FindForAccountAsync(identity.AccountId, cancellationToken);
        if (operation is null || operation.Id != identity.OperationId || operation.CreatedAt != identity.AcceptedAt)
            throw new CryptographicException("Deletion status receipt does not identify this operation.");
        await operations.AcknowledgeReceiptAsync(operation.Id, operation.UserProfileId, cancellationToken);
        return await operations.FindForAccountAsync(identity.AccountId, cancellationToken)
            ?? throw new InvalidDataException("Acknowledged deletion operation is missing.");
    }

    private static AccountDeletionOperationDto Describe(AccountDeletionOperationEntity operation, string? receipt)
    {
        var operationId = operation.Id.ToString(CultureInfo.InvariantCulture);
        if (operation.Status == "completed" && operation.Stage == "completed")
            return new("completed", true, null, 0, receipt, operationId);
        if (operation.Status == "attention")
        {
            var apple = operation.Stage == "apple_exchange_uncertain"
                && operation.FailureCode == "account_deletion_apple_reauthorization_required";
            return new(apple ? "reauthorization_required" : "reconciliation_required", false,
                apple ? "account_deletion_apple_reauthorization_required" : "account_deletion_reconciliation_required", 0, receipt, operationId);
        }
        if (operation.Status is "awaiting_receipt" or "pending" or "processing")
            return new("pending", false, null, 5, receipt, operationId);
        return new("reconciliation_required", false, "account_deletion_reconciliation_required", 0, receipt, operationId);
    }
}
