using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

/// <summary>Owns account-bound deletion recovery without replaying an uncertain destructive request.</summary>
public sealed class ClientAccountDeletionService(
    KanbanApiClient api,
    IApiAccessTokenProvider tokens,
    IBackendSessionService session,
    IClientAccountDeletionReceiptStore receipts,
    IClientAccountDeletionSessionControl sessionControl,
    TimeProvider? clock = null) : IClientAccountDeletionService
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private (ClientAccountDeletionOwner Owner, string OperationId)? _verifiedCompletion;

    public ClientAccountDeletionOwner? GetRecoveryOwner()
    {
        var accountId = session.GetRememberedUser()?.Id ?? receipts.LastAccountId;
        return accountId is > 0 ? new(accountId.Value, session.AuthenticationGeneration) : null;
    }

    public async Task<bool> IsSupportedAsync(ClientAccountDeletionOwner owner, CancellationToken cancellationToken)
    {
        var token = await RequireTokenAsync(owner, cancellationToken);
        var supported = await api.SupportsDurableAccountDeletionAsync(cancellationToken, token);
        VerifyOwner(owner);
        return supported;
    }

    public bool HasSavedRecovery(ClientAccountDeletionOwner owner)
    {
        VerifyOwner(owner, allowSignedOut: true);
        return receipts.Read(owner.AccountId) is not null;
    }

    public async Task<AccountDeletionOperationDto?> RecoverAsync(ClientAccountDeletionOwner owner, CancellationToken cancellationToken)
    {
        VerifyOwner(owner, allowSignedOut: true);
        var saved = receipts.Read(owner.AccountId);
        if (saved is { ConfirmedCompletion: true, State: "completed", StatusReceipt.Length: 0, AwaitingAdmission: false })
        {
            _verifiedCompletion = (owner, saved.OperationId);
            return new("completed", true, null, 0, null, saved.OperationId, saved.Warnings, saved.WarningCodes);
        }
        if (saved is not null && saved.FirstSavedAt + TimeSpan.FromDays(7) <= _clock.GetUtcNow())
        {
            var expired = saved with { StatusReceipt = string.Empty, State = "reconciliation_required",
                FailureCode = "account_deletion_receipt_expired", AwaitingAdmission = true };
            sessionControl.CommitRecoveryState(owner, () => receipts.Save(expired));
            return new("reconciliation_required", false, "account_deletion_receipt_expired", 0, null, saved.OperationId);
        }
        if (saved is { State: "pending" } && saved.NextCheckAt > _clock.GetUtcNow())
            return CachedStatus(saved);
        if (saved is { AwaitingAdmission: false })
        {
            var status = await ReadSavedStatusAsync(owner, saved, cancellationToken);
            VerifyOwner(owner, allowSignedOut: true);
            if (status.OperationId != saved.OperationId)
                throw new InvalidDataException("The deletion status does not match the saved operation.");
            Persist(owner, status, saved.FirstSavedAt);
            return await AcknowledgePreparedAsync(owner, status, cancellationToken);
        }
        if (session.GetRememberedUser() is null) return saved is null ? null : CachedStatus(saved);
        var token = await RequireTokenAsync(owner, cancellationToken);
        AccountDeletionOperationDto? current;
        try { current = await api.GetCurrentAccountDeletionAsync(cancellationToken, token); }
        catch (KanbanApiException exception) when (saved is not null && exception.RetryAfter is { } retry)
        {
            SaveRetryDelay(owner, saved, retry);
            throw;
        }
        VerifyOwner(owner);
        if (current is null) return saved is null ? null : CachedStatus(saved);
        Persist(owner, current);
        return await AcknowledgePreparedAsync(owner, current, cancellationToken);
    }

    public async Task<AccountDeletionOperationDto> BeginAsync(ClientAccountDeletionOwner owner, AccountDeletionRequestDto request,
        CancellationToken cancellationToken)
    {
        // Discover accepted work before admission; retries may only read status, never submit another deletion.
        var current = await RecoverAsync(owner, cancellationToken);
        if (current is not null) return current;
        var token = await RequireTokenAsync(owner, cancellationToken);
        // Persist uncertainty before dispatch. A lost response or concurrent current/404
        // must never enable a second destructive admission request after restart.
        var marker = new AccountDeletionRecoveryReceipt(owner.AccountId, "local:" + Guid.NewGuid().ToString("N"),
            string.Empty, _clock.GetUtcNow(), _clock.GetUtcNow().AddSeconds(30), "pending", "account_deletion_admission_uncertain", true);
        sessionControl.CommitRecoveryState(owner, () => receipts.Save(marker));
        var accepted = await api.BeginAccountDeletionAsync(request, cancellationToken, token);
        VerifyOwner(owner);
        Persist(owner, accepted);
        return await AcknowledgePreparedAsync(owner, accepted, cancellationToken);
    }

    public async Task<AccountDeletionOperationDto> ReauthorizeAsync(ClientAccountDeletionOwner owner, string appleGrant,
        CancellationToken cancellationToken)
    {
        var token = await RequireTokenAsync(owner, cancellationToken);
        var saved = receipts.Read(owner.AccountId);
        var resumed = await api.ReauthorizeAccountDeletionAsync(new(AppleReauthorizationGrant: appleGrant), cancellationToken, token);
        VerifyOwner(owner);
        if (saved is not null && resumed.OperationId != saved.OperationId)
            throw new InvalidDataException("The reauthorized deletion does not match the saved operation.");
        Persist(owner, resumed, saved?.FirstSavedAt);
        return resumed;
    }

    public void CompleteLocalRecovery(ClientAccountDeletionOwner owner, string operationId)
    {
        VerifyOwner(owner, allowSignedOut: true);
        var saved = receipts.Read(owner.AccountId);
        if (saved?.OperationId != operationId || _verifiedCompletion != (owner, operationId))
            throw new InvalidOperationException("The completed deletion does not match this account's recovery entry.");
        sessionControl.CompleteDeletedAccount(owner);
        // Keep the nonsecret completion marker until the UI's local cleanup succeeds.
        // A restart can then resume cleanup without another server request or receipt.
        _verifiedCompletion = null;
    }

    private async Task<string> RequireTokenAsync(ClientAccountDeletionOwner owner, CancellationToken cancellationToken)
    {
        VerifyOwner(owner);
        var token = await tokens.GetAccessTokenAsync(cancellationToken);
        VerifyOwner(owner);
        return !string.IsNullOrWhiteSpace(token) ? token : throw new UnauthorizedAccessException("Sign in to recover account deletion.");
    }

    public void AcknowledgeLocalCleanup(ClientAccountDeletionOwner owner, string operationId)
    {
        VerifyOwner(owner, allowSignedOut: true);
        sessionControl.CommitRecoveryState(owner, () =>
        {
            var saved = receipts.Read(owner.AccountId);
            if (saved is not { ConfirmedCompletion: true } || saved.OperationId != operationId)
                throw new InvalidOperationException("The local cleanup does not match a confirmed deletion.");
            receipts.Remove(owner.AccountId, operationId);
        });
    }

    private async Task<AccountDeletionOperationDto> AcknowledgePreparedAsync(ClientAccountDeletionOwner owner,
        AccountDeletionOperationDto operation, CancellationToken cancellationToken)
    {
        if (operation.State != "pending" || session.GetRememberedUser() is null) return operation;
        var saved = receipts.Read(owner.AccountId);
        if (saved is null || saved.OperationId != operation.OperationId || saved.StatusReceipt != operation.StatusReceipt)
            throw new InvalidOperationException("Deletion recovery was not saved. Sign in and recover its status before continuing.");
        var token = await RequireTokenAsync(owner, cancellationToken);
        AccountDeletionOperationDto acknowledged;
        try
        {
            acknowledged = await api.AcknowledgeAccountDeletionAsync(saved.StatusReceipt, cancellationToken, token);
        }
        catch (KanbanApiException exception) when (exception.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            // A completed workflow may already have removed its authenticated session.
            // Only the saved receipt can establish completion; an unauthorized response cannot.
            VerifyOwner(owner, allowSignedOut: true);
            acknowledged = await api.GetAccountDeletionStatusAsync(saved.StatusReceipt, cancellationToken);
        }
        catch (KanbanApiException exception) when (exception.RetryAfter is { } retry)
        {
            SaveRetryDelay(owner, saved, retry);
            throw;
        }
        VerifyOwner(owner, allowSignedOut: true);
        if (acknowledged.OperationId != saved.OperationId)
            throw new InvalidDataException("The deletion acknowledgment does not match the saved operation.");
        Persist(owner, acknowledged, saved.FirstSavedAt);
        return acknowledged;
    }

    private void VerifyOwner(ClientAccountDeletionOwner owner, bool allowSignedOut = false)
    {
        var account = session.GetRememberedUser();
        if (session.AuthenticationGeneration != owner.AuthenticationGeneration
            || account?.Id != owner.AccountId && !(allowSignedOut && account is null))
            throw new OperationCanceledException("The account changed during deletion recovery.");
    }

    private void Persist(ClientAccountDeletionOwner owner, AccountDeletionOperationDto operation, DateTimeOffset? firstSavedAt = null)
    {
        if (string.IsNullOrWhiteSpace(operation.OperationId))
            throw new InvalidDataException("The deletion response has no operation identity.");
        if (operation.Deleted)
        {
            sessionControl.CommitRecoveryState(owner, () =>
            {
                receipts.Save(new(owner.AccountId, operation.OperationId, string.Empty,
                    firstSavedAt ?? receipts.Read(owner.AccountId)?.FirstSavedAt ?? _clock.GetUtcNow(),
                    State: "completed", ConfirmedCompletion: true,
                    Warnings: operation.Warnings?.ToArray(), WarningCodes: operation.WarningCodes?.ToArray()));
                _verifiedCompletion = (owner, operation.OperationId);
            });
            return;
        }
        if (string.IsNullOrWhiteSpace(operation.StatusReceipt))
        {
            if (operation.State == "pending") throw new InvalidDataException("Deletion recovery has no native status receipt.");
            sessionControl.CommitRecoveryState(owner, () => receipts.Save(new(owner.AccountId, operation.OperationId,
                string.Empty, firstSavedAt ?? receipts.Read(owner.AccountId)?.FirstSavedAt ?? _clock.GetUtcNow(),
                State: operation.State, FailureCode: operation.FailureCode, AwaitingAdmission: true)));
            return;
        }
        sessionControl.CommitRecoveryState(owner, () =>
        {
            receipts.Save(new(owner.AccountId, operation.OperationId, operation.StatusReceipt,
                firstSavedAt ?? receipts.Read(owner.AccountId)?.FirstSavedAt ?? _clock.GetUtcNow(),
                _clock.GetUtcNow().AddSeconds(operation.RetryAfterSeconds), operation.State, operation.FailureCode));
            if (operation.Deleted) _verifiedCompletion = (owner, operation.OperationId);
        });
    }

    private AccountDeletionOperationDto CachedStatus(AccountDeletionRecoveryReceipt saved) => new(
        saved.State ?? "pending", false, saved.FailureCode,
        Math.Max(0, (int)Math.Ceiling((saved.NextCheckAt - _clock.GetUtcNow()).TotalSeconds)),
        string.IsNullOrEmpty(saved.StatusReceipt) ? null : saved.StatusReceipt, saved.OperationId);

    private async Task<AccountDeletionOperationDto> ReadSavedStatusAsync(ClientAccountDeletionOwner owner,
        AccountDeletionRecoveryReceipt saved, CancellationToken cancellationToken)
    {
        try { return await api.GetAccountDeletionStatusAsync(saved.StatusReceipt, cancellationToken); }
        catch (KanbanApiException exception) when (exception.RetryAfter is { } retry)
        {
            SaveRetryDelay(owner, saved, retry);
            throw;
        }
    }

    private void SaveRetryDelay(ClientAccountDeletionOwner owner, AccountDeletionRecoveryReceipt saved, TimeSpan retry) =>
        sessionControl.CommitRecoveryState(owner, () => receipts.Save(saved with
        { NextCheckAt = _clock.GetUtcNow() + retry, State = saved.State ?? "pending" }));
}
