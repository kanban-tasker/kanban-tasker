using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class AccountPlanViewModel
{
    private IClientAccountDeletionService? _accountDeletion;
    private ClientAccountDeletionObserver? _deletionObserver;
    private bool _deletionProgressStarted;
    public bool ShowDeletionBlockingDialog => HasPendingAccountDeletion || _deletionProgressStarted;
    public bool IsDeletionInProgress => _deletionProgressStarted || (_deletionRecoveryBusy && HasPendingAccountDeletion);
    private IClientAccountDeletionSessionControl? _accountDeletionSession;
    private AccountDeletionOperationDto? _deletionOperation;
    private DateTimeOffset _deletionNextCheck;
    private bool _deletionRecoveryBusy;
    private int? _deletionAccountId;
    private string _deletionRecoveryMessage = string.Empty;

    public IAsyncRelayCommand CheckAccountDeletionCommand { get; private set; } = null!;
    public IAsyncRelayCommand ReauthorizeAccountDeletionCommand { get; private set; } = null!;
    public bool ShowAccountDeletionRecovery => (_deletionAccountId is not null || _deletionProgressStarted)
        && !string.IsNullOrEmpty(_deletionRecoveryMessage);
    public string AccountDeletionRecoveryMessage => _deletionRecoveryMessage;
    public bool HasPendingAccountDeletion => _deletionOperation is { Deleted: false };
    public bool NeedsDeletionReauthorization => _deletionOperation?.State == "reauthorization_required";

    private void InitializeDeletionRecovery(IClientAccountDeletionService? service, IClientAccountDeletionSessionControl? sessionControl)
    {
        _accountDeletion = service;
        _accountDeletionSession = sessionControl;
        CheckAccountDeletionCommand = new AsyncRelayCommand(CheckAccountDeletionAsync,
            () => !_deletionRecoveryBusy && !IsBillingBusy && _accountDeletion is not null);
        ReauthorizeAccountDeletionCommand = new AsyncRelayCommand(ReauthorizeAccountDeletionAsync,
            () => !_deletionRecoveryBusy && !IsBillingBusy && NeedsDeletionReauthorization && CurrentUser is not null && _accountDeletionSession is not null);
    }

    private async Task<bool> RecoverDeletionOnEntryAsync()
    {
        if (_accountDeletion is null) return false;
        await CheckAccountDeletionAsync();
        return HasPendingAccountDeletion;
    }

    private async Task CheckAccountDeletionAsync()
    {
        if (_deletionRecoveryBusy || IsBillingBusy || _accountDeletion is null) return;
        if (_accountDeletion.GetRecoveryOwner() is not { } owner)
        {
            ResetDeletionRecovery();
            return;
        }
        if (DateTimeOffset.UtcNow < _deletionNextCheck)
        {
            SetDeletionMessage($"Account deletion is still processing. Check again after {_deletionNextCheck.ToLocalTime():T}.");
            return;
        }
        var generation = _cloudAuthenticationGeneration;
        _deletionRecoveryBusy = true;
        _isAccountRemovalRunning = true;
        IsBillingBusy = true;
        NotifyDeletionRecovery();
        try
        {
            var hasSavedRecovery = _accountDeletion.HasSavedRecovery(owner);
            if (hasSavedRecovery) _deletionAccountId = owner.AccountId;
            if (!hasSavedRecovery && _backendSessionService.GetRememberedUser() is not null
                && !await _accountDeletion.IsSupportedAsync(owner, CancellationToken.None)) return;
            var operation = await _accountDeletion.RecoverAsync(owner, CancellationToken.None);
            if (!IsDeletionOwnerCurrent(owner, generation)) return;
            if (operation is not null)
            {
                await ApplyDeletionOperationAsync(owner, operation, generation);
                await ObserveDeletionAsync(owner, operation, generation);
            }
            else ResetDeletionRecovery();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            if (IsDeletionOwnerCurrent(owner, generation) && (_deletionAccountId == owner.AccountId || _deletionProgressStarted))
            {
                if (exception is KanbanApiException { RetryAfter: { } retry }) _deletionNextCheck = DateTimeOffset.UtcNow + retry;
                SetDeletionMessage("Account deletion status could not be checked. Nothing is assumed complete. " + FormatBillingError(exception));
            }
        }
        finally
        {
            _deletionRecoveryBusy = false;
            _isAccountRemovalRunning = false;
            IsBillingBusy = false;
            NotifyDeletionRecovery();
        }
    }

    private async Task<AccountDeletionResultDto?> TryBeginDurableDeletionAsync(CloudAccountOperation account, AccountDeletionRequestDto request)
    {
        if (_accountDeletion is null) return null;
        var owner = new ClientAccountDeletionOwner(account.AccountId, account.BackendGeneration);
        if (!await _accountDeletion.IsSupportedAsync(owner, CancellationToken.None)) return null;
        if (!IsCloudAccountOperationCurrent(account)) throw new OperationCanceledException();
        if (HasAppleIdentity)
        {
            if (_accountDeletionSession is null) throw new InvalidOperationException("Apple deletion verification is unavailable.");
            var grant = await _accountDeletionSession.ReauthorizeDeletionAsync(owner, CancellationToken.None);
            if (!IsCloudAccountOperationCurrent(account)) throw new OperationCanceledException();
            request = request with { AppleReauthorizationGrant = grant };
        }
        _deletionProgressStarted = true;
        SetDeletionMessage("Deleting your account and cloud data. Please wait for confirmation.");
        try
        {
            AccountDeletionOperationDto operation;
            try
            {
                operation = await _accountDeletion.BeginAsync(owner, request, CancellationToken.None);
            }
            catch (Exception) when (IsCloudAccountOperationCurrent(account))
            {
                _deletionAccountId = owner.AccountId;
                _deletionOperation = new("pending", false, "account_deletion_admission_uncertain", 0, null);
                _deletionNextCheck = DateTimeOffset.UtcNow.AddSeconds(30);
                SetDeletionMessage("The deletion request could not be confirmed. Check its status before any further action; do not submit another request.");
                throw;
            }
            if (!IsCloudAccountOperationCurrent(account)) throw new OperationCanceledException();
            await ApplyDeletionOperationAsync(owner, operation, account.Generation);
            var latest = await ObserveDeletionAsync(owner, operation, account.Generation);
            return new(latest.Deleted, latest.Deleted ? "Cloud account deletion is complete. Local data is preserved." : _deletionRecoveryMessage,
                null, latest.Warnings ?? [], latest.WarningCodes);
        }
        finally { _deletionProgressStarted = false; NotifyDeletionRecovery(); }
    }

    private Task<AccountDeletionOperationDto> ObserveDeletionAsync(ClientAccountDeletionOwner owner, AccountDeletionOperationDto operation, long generation) =>
        _deletionObserver is null || _accountDeletion is null ? Task.FromResult(operation) :
        _deletionObserver.ObserveAsync(operation,
            () => _accountDeletion.RecoverAsync(owner, CancellationToken.None),
            next => ApplyDeletionOperationAsync(owner, next, generation),
            () => IsDeletionOwnerCurrent(owner, generation));

    private async Task ReauthorizeAccountDeletionAsync()
    {
        if (_deletionRecoveryBusy || IsBillingBusy || _accountDeletion is null || _accountDeletionSession is null
            || !NeedsDeletionReauthorization || CaptureCloudAccountOperation() is not { } account) return;
        var owner = new ClientAccountDeletionOwner(account.AccountId, account.BackendGeneration);
        _deletionRecoveryBusy = true;
        _isAccountRemovalRunning = true;
        IsBillingBusy = true;
        NotifyDeletionRecovery();
        try
        {
            var grant = await _accountDeletionSession.ReauthorizeDeletionAsync(owner, CancellationToken.None);
            if (!IsCloudAccountOperationCurrent(account)) return;
            var operation = await _accountDeletion.ReauthorizeAsync(owner, grant, CancellationToken.None);
            if (IsCloudAccountOperationCurrent(account))
            {
                await ApplyDeletionOperationAsync(owner, operation, account.Generation);
                await ObserveDeletionAsync(owner, operation, account.Generation);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            if (IsCloudAccountOperationCurrent(account))
                SetDeletionMessage(FormatBillingError(exception));
        }
        finally
        {
            _deletionRecoveryBusy = false;
            _isAccountRemovalRunning = false;
            IsBillingBusy = false;
            NotifyDeletionRecovery();
        }
    }

    private async Task ApplyDeletionOperationAsync(ClientAccountDeletionOwner owner, AccountDeletionOperationDto operation, long generation)
    {
        _deletionAccountId = owner.AccountId;
        _deletionOperation = operation;
        _deletionNextCheck = DateTimeOffset.UtcNow.AddSeconds(Math.Max(0, operation.RetryAfterSeconds));
        SetDeletionMessage(operation.State switch
        {
            "completed" => "Cloud account deletion is complete. Local data is preserved.",
            "reauthorization_required" => "Account deletion needs fresh Apple verification. Continue verification to resume the existing request.",
            "reconciliation_required" => "Account deletion needs support review. Do not submit another deletion request.",
            _ => "Your account deletion is still processing. Your account has not been deleted yet. Check its status below."
        });
        if (operation.FailureCode == "account_deletion_admission_uncertain")
            SetDeletionMessage("The deletion request has not been confirmed. Check status later or contact support. Do not submit another request.");
        if (operation.Warnings is { Count: > 0 })
            SetDeletionMessage(_deletionRecoveryMessage + " " + string.Join(" ", operation.Warnings));
        if (!operation.Deleted) return;
        _accountDeletion!.CompleteLocalRecovery(owner, operation.OperationId!);
        var cleanupOwner = owner with { AuthenticationGeneration = _backendSessionService.AuthenticationGeneration };
        bool OwnsCompletion() => generation == _cloudAuthenticationGeneration && _backendSessionService.GetRememberedUser() is null
            && cleanupOwner.AuthenticationGeneration == _backendSessionService.AuthenticationGeneration
            && (CurrentUser is null || CurrentUser.Id == owner.AccountId);
        if (OwnsCompletion() && await ApplyDeletedCloudAccountStateAsync(OwnsCompletion) && OwnsCompletion())
        {
            _accountDeletion.AcknowledgeLocalCleanup(cleanupOwner, operation.OperationId!);
            // Completion is presented by the deletion action, not retained as recovery UI.
            // Only clear after cleanup is acknowledged so interrupted cleanup remains recoverable.
            ResetDeletionRecovery();
        }
    }

    private void SetDeletionMessage(string message)
    {
        _deletionRecoveryMessage = message;
        NotifyDeletionRecovery();
    }

    private void ResetDeletionRecovery()
    {
        _deletionAccountId = null;
        _deletionOperation = null;
        _deletionNextCheck = default;
        SetDeletionMessage(string.Empty);
    }

    private bool IsDeletionOwnerCurrent(ClientAccountDeletionOwner owner, long generation) =>
        generation == _cloudAuthenticationGeneration && owner.AuthenticationGeneration == _backendSessionService.AuthenticationGeneration
        && (_backendSessionService.GetRememberedUser() is not { } user || user.Id == owner.AccountId)
        && (CurrentUser is null || CurrentUser.Id == owner.AccountId);

    private void NotifyDeletionRecovery()
    {
        OnPropertyChanged(nameof(ShowDeletionBlockingDialog));
        OnPropertyChanged(nameof(IsDeletionInProgress));
        OnPropertyChanged(nameof(ShowUnavailableBillingCard));
        OnPropertyChanged(nameof(ShowAccountDeletionRecovery));
        OnPropertyChanged(nameof(AccountDeletionRecoveryMessage));
        OnPropertyChanged(nameof(HasPendingAccountDeletion));
        OnPropertyChanged(nameof(NeedsDeletionReauthorization));
        OnPropertyChanged(nameof(CanDeleteCloudAccount));
        CheckAccountDeletionCommand?.NotifyCanExecuteChanged();
        ReauthorizeAccountDeletionCommand?.NotifyCanExecuteChanged();
    }
}
