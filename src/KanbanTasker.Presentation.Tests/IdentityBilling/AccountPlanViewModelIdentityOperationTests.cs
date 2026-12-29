using System.Reflection;
using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class AccountPlanViewModelIdentityOperationTests
{
    [Fact]
    public async Task DismissHidesNoticeWithoutLosingInternalPendingStateCooldownOrCallingBilling()
    {
        var coordinator = new PendingReturnStub
        {
            PendingCheckoutMessage = "Payment hasn't been confirmed yet.",
            PaymentStatusRetryAfter = TimeSpan.FromSeconds(28)
        };
        var billing = Stub<IClientBillingService>();
        ((DefaultProxy)(object)billing).Handler = _ => throw new InvalidOperationException("Dismiss must not request billing");
        var model = CreateViewModel(new FakeBackendSessionService(), billing: billing, returns: coordinator);
        Assert.True(model.ShowPendingPaymentNotice);
        Assert.True(model.DismissPendingPaymentCommand.CanExecute(null));
        model.DismissPendingPaymentCommand.Execute(null);
        Assert.False(model.ShowPendingPaymentNotice);
        Assert.True(model.HasPendingPayment);
        Assert.False(model.DismissPendingPaymentCommand.CanExecute(null));
        Assert.Contains("28s", model.CheckPendingPaymentLabel);
        Assert.False(model.CheckPendingPaymentCommand.CanExecute(null));
        Assert.Equal(0, coordinator.Checks);
        model.RefreshCheckoutReturnPresentation();
        var reopened = CreateViewModel(new FakeBackendSessionService(), billing: billing, returns: coordinator);
        Assert.False(reopened.ShowPendingPaymentNotice);
        Assert.True(reopened.HasPendingPayment);
        coordinator.PaymentStatusRetryAfter = TimeSpan.Zero;
        coordinator.CanCheckPaymentStatus = true;
        coordinator.RaiseChanged();
        await reopened.CheckPendingPaymentCommand.ExecuteAsync(null);
        Assert.Equal(1, coordinator.Checks);
        Assert.False(reopened.ShowPendingPaymentNotice);
        coordinator.PendingCheckoutMessage = null;
        coordinator.CanCheckPaymentStatus = false;
        coordinator.RaiseChanged();
        Assert.False(model.ShowPendingPaymentNotice);
        Assert.False(model.HasPendingPayment);
        Assert.False(reopened.HasPendingPayment);
    }

    [Fact]
    public void DismissIsDisabledDuringConfirmationAndNewNoticeCanAppear()
    {
        var coordinator = new PendingReturnStub { PendingCheckoutMessage = "Pending", IsConfirmingCheckout = true };
        var model = CreateViewModel(new FakeBackendSessionService(), returns: coordinator);
        Assert.False(model.DismissPendingPaymentCommand.CanExecute(null));
        coordinator.IsConfirmingCheckout = false;
        coordinator.RaiseChanged();
        model.DismissPendingPaymentCommand.Execute(null);
        Assert.False(model.ShowPendingPaymentNotice);
        coordinator.IsPendingCheckoutBannerDismissed = false; // Owner publishes a new checkout.
        coordinator.RaiseChanged();
        Assert.True(model.ShowPendingPaymentNotice);
    }

    [Theory]
    [InlineData("Checkout opened in your browser. After payment, return to Kanban Tasker.", true)]
    [InlineData("Cloud access is unavailable.", false)]
    public async Task PendingPaymentProjectionClearsOnlyObsoleteCheckoutFeedbackWithoutRefresh(string feedback, bool clears)
    {
        var coordinator = new PendingReturnStub();
        var billing = Stub<IClientBillingService>();
        ((DefaultProxy)(object)billing).Handler = _ => throw new InvalidOperationException("Presentation must not request billing");
        var model = CreateViewModel(new FakeBackendSessionService(), billing: billing, returns: coordinator);
        typeof(AccountPlanViewModel).GetProperty(nameof(AccountPlanViewModel.BillingActionMessage))!.SetValue(model, feedback);
        coordinator.PendingCheckoutMessage = "Payment hasn't been confirmed yet.";
        coordinator.PaymentStatusRetryAfter = TimeSpan.FromSeconds(28);
        coordinator.RaiseChanged();
        model.RefreshCheckoutReturnPresentation();
        Assert.Equal(clears ? string.Empty : feedback, model.BillingActionMessage);
        Assert.True(model.HasPendingPayment);
        Assert.Contains("28s", model.CheckPendingPaymentLabel);
        Assert.False(model.CheckPendingPaymentCommand.CanExecute(null));
        Assert.Equal(0, coordinator.Checks);
        coordinator.PaymentStatusRetryAfter = TimeSpan.Zero;
        coordinator.CanCheckPaymentStatus = true;
        model.RefreshCheckoutReturnPresentation();
        Assert.True(model.CheckPendingPaymentCommand.CanExecute(null));
        await model.CheckPendingPaymentCommand.ExecuteAsync(null);
        Assert.Equal(1, coordinator.Checks);
        coordinator.PendingCheckoutMessage = null;
        coordinator.CanCheckPaymentStatus = false;
        coordinator.RaiseChanged();
        Assert.False(model.HasPendingPayment);
        Assert.False(model.CheckPendingPaymentCommand.CanExecute(null));
    }

    private sealed class PendingReturnStub : IBillingCheckoutPresentation
    {
        public bool IsConfirmingCheckout { get; set; }
        public string? PendingCheckoutMessage { get; set; }
        public bool IsPendingCheckoutBannerDismissed { get; set; }
        public bool CanCheckPaymentStatus { get; set; }
        public TimeSpan PaymentStatusRetryAfter { get; set; }
        public int Checks { get; private set; }
        public event EventHandler? ConfirmationProgressChanged;
        public void RaiseChanged() => ConfirmationProgressChanged?.Invoke(this, EventArgs.Empty);
        public Task CheckPaymentStatusAsync(CancellationToken cancellationToken = default) { Checks++; return Task.CompletedTask; }
        public void DismissPendingCheckoutBanner() { IsPendingCheckoutBannerDismissed = true; RaiseChanged(); }
        public void QueueActivationUri(Uri uri) => throw new NotSupportedException();
        public void MarkPortalOpened() => throw new NotSupportedException();
        public Task ProcessPendingAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task ProcessAppActivatedAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public string? ConsumeStatusMessage() => null;
    }
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task RecoveryDialogAndLateResultRetainOriginalSession(bool replaceBeforeDispatch, bool fails)
    {
        var backend = new FakeBackendSessionService();
        var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new FakeOffboarding(Task.FromResult(new LocalCloudMigrationResult { Success = false, Message = "unused" })) { RecoveryResult = completion.Task };
        var model = CreateViewModel(backend, offboarding: service);
        var owner = model.CaptureLocalSaveRecoveryOwner();
        if (replaceBeforeDispatch) backend.AuthenticationGeneration++;
        var pending = model.RepairLocalSaveAsync(new("fixture", true, 1, "local recovery"), owner);
        var message = model.CloudActionMessage;
        if (!replaceBeforeDispatch) backend.AuthenticationGeneration++;
        if (fails) completion.SetException(new InvalidOperationException("Old recovery failure"));
        else completion.SetResult("Old recovery result");
        await pending;
        Assert.Equal(replaceBeforeDispatch ? 0 : 1, service.RecoveryCalls);
        Assert.Equal(message, model.CloudActionMessage);
        Assert.False(model.IsBillingBusy);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BackendReplacementBeforeUiNotificationSuppressesLinkCompletion(bool fails)
    {
        var backend = new FakeBackendSessionService();
        var model = CreateViewModel(backend);
        ApplyCurrentUser(model, CreateUser());
        var pending = ((IAsyncRelayCommand)model.LinkGoogleIdentityCommand).ExecuteAsync(null);
        backend.AuthenticationGeneration++;
        var status = model.IdentityStatus;
        if (fails) backend.GoogleLinkResult.SetException(new InvalidOperationException("Old account error"));
        else backend.GoogleLinkResult.SetResult(new IdentityLinkResponseDto { User = CreateUser(), Result = "linked" });
        await pending;
        Assert.Equal(status, model.IdentityStatus);
        Assert.False(model.IsBillingBusy);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnlinkRetainsDialogOwnerThroughReauthorization(bool replaceBeforeDispatch)
    {
        var backend = new FakeBackendSessionService();
        var model = CreateViewModel(backend);
        ApplyCurrentUser(model, CreateUser());
        var target = Assert.Single(model.LinkedIdentityItems, identity => identity.ProviderName == "Microsoft");
        var survivor = Assert.Single(model.LinkedIdentityItems, identity => identity.ProviderName == "Google");
        var account = model.CaptureCloudAccountOperation();
        if (replaceBeforeDispatch) backend.AuthenticationGeneration++;
        var pending = model.UnlinkIdentityAsync(target, survivor, account);
        if (!replaceBeforeDispatch)
        {
            Assert.Equal(account!.BackendGeneration, backend.ReauthorizationGeneration);
            backend.AuthenticationGeneration++;
            backend.Reauthorization.SetResult("synthetic-grant");
        }
        await pending;
        Assert.False(backend.UnlinkStarted.Task.IsCompleted);
        Assert.False(model.IsBillingBusy);
        if (replaceBeforeDispatch) Assert.Null(backend.ReauthorizationGeneration);
    }

    [Fact]
    public async Task OrdinaryOffboardingKeepsBusyUntilInvalidatedTransferExits()
    {
        var backend = new FakeBackendSessionService();
        var response = new TaskCompletionSource<LocalCloudMigrationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var offboarding = new FakeOffboarding(response.Task);
        var model = CreateViewModel(backend, dataMode: new FakeDataMode(), offboarding: offboarding);
        ApplyCurrentUser(model, CreateUser());
        SetCloudAccountResolving(model, false);
        RefreshWorkspaceDataModeStatus(model);
        var pending = model.SaveCloudWorkspacesLocallyForAccountAsync(model.CaptureCloudAccountOperation());
        Assert.Equal(1, offboarding.Calls);
        backend.RaiseSessionChanged(BackendSessionChangeReason.Invalidated);
        Assert.True(model.IsBillingBusy);
        ApplyCurrentUser(model, CreateUser());
        Assert.False(await model.SaveCloudWorkspacesLocallyForAccountAsync(model.CaptureCloudAccountOperation()));
        Assert.Equal(1, offboarding.Calls);
        response.SetResult(new LocalCloudMigrationResult { Success = false });
        Assert.False(await pending);
        Assert.False(model.IsBillingBusy);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OffboardingRejectsBackendGenerationChangeBeforeUiReceivesIt(bool deletion)
    {
        var backend = new FakeBackendSessionService();
        var offboarding = new FakeOffboarding(Task.FromResult(new LocalCloudMigrationResult { Success = true }));
        var model = CreateViewModel(backend, dataMode: new FakeDataMode(), offboarding: offboarding);
        ApplyCurrentUser(model, CreateUser());
        SetCloudAccountResolving(model, false);
        RefreshWorkspaceDataModeStatus(model);
        var account = model.CaptureCloudAccountOperation();
        backend.AuthenticationGeneration++;
        Assert.False(await (deletion ? model.SaveCloudWorkspacesLocallyForAccountDeletionAsync(account)
            : model.SaveCloudWorkspacesLocallyForAccountAsync(account)));
        Assert.Equal(0, offboarding.Calls);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompletedLocalSaveRemainsSuccessfulWhenBillingReconciliationFails(bool staleOwner)
    {
        var mode = new FakeDataMode();
        var offboarding = new FakeOffboarding(Task.FromResult(new LocalCloudMigrationResult
            { Success = true, Message = "Local save completed." })) { BeforeSave = () => mode.SetModeAsync(WorkspaceDataMode.Local) };
        var billing = Stub<IClientBillingService>();
        ((DefaultProxy)(object)billing).Handler = _ => throw (staleOwner
            ? new ClientBillingAccountChangedException("Old request owner") : new HttpRequestException("Billing unavailable"));
        var model = CreateViewModel(new FakeBackendSessionService(), dataMode: mode, offboarding: offboarding, billing: billing);
        ApplyCurrentUser(model, CreateUser());
        SetCloudAccountResolving(model, false);
        RefreshWorkspaceDataModeStatus(model);
        Assert.True(await model.SaveCloudWorkspacesLocallyForAccountAsync(model.CaptureCloudAccountOperation()));
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
        Assert.Contains("Local save completed", model.CloudActionMessage);
        Assert.DoesNotContain("Cloud mode is still active", model.CloudActionMessage);
        Assert.False(model.IsBillingBusy);
    }

    [Fact]
    public async Task LocalModeConfirmationRechecksAvailabilityAfterDialogOpened()
    {
        var offboarding = new FakeOffboarding(Task.FromResult(new LocalCloudMigrationResult { Success = true }));
        var mode = new FakeDataMode();
        var model = CreateViewModel(new FakeBackendSessionService(), dataMode: mode, offboarding: offboarding);
        ApplyCurrentUser(model, CreateUser());
        SetCloudAccountResolving(model, false);
        RefreshWorkspaceDataModeStatus(model);
        Assert.True(model.ShowSaveCloudWorkspacesLocally);
        var account = model.CaptureCloudAccountOperation();
        await mode.SetModeAsync(WorkspaceDataMode.Local);
        RefreshWorkspaceDataModeStatus(model);
        Assert.False(model.ShowSaveCloudWorkspacesLocally);
        Assert.False(await model.SaveCloudWorkspacesLocallyForAccountAsync(account));
        Assert.Equal(0, offboarding.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DialogConfirmationsRejectReplacementOrReauthenticatedAccount(bool sameAccount)
    {
        var backend = new FakeBackendSessionService();
        var model = CreateViewModel(backend);
        ApplyCurrentUser(model, CreateUser());
        var emailAccount = model.CaptureCloudAccountOperation();
        var signOut = model.CaptureCloudSignOutConfirmation();
        backend.RaiseSessionChanged(BackendSessionChangeReason.Invalidated);
        ApplyCurrentUser(model, sameAccount ? CreateUser() : new AuthUserDto { Id = 99 });
        await model.UpdateBillingContactAsync("original@example.com", emailAccount);
        await model.SignOutCloudAccountForConfirmationAsync(signOut);
        Assert.Equal(0, backend.BillingContactCalls);
        Assert.Equal(0, backend.SignOutCalls);
        Assert.Equal(sameAccount ? 7 : 99, model.CurrentUser?.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignOutConfirmationSupportsCurrentAccountAndRecoverableNoUser(bool hasUser)
    {
        var backend = new FakeBackendSessionService();
        var mode = new FakeDataMode();
        var model = CreateViewModel(backend, dataMode: mode);
        if (hasUser) ApplyCurrentUser(model, CreateUser());
        var confirmation = model.CaptureCloudSignOutConfirmation();
        backend.SignOutResult.SetResult();
        await model.SignOutCloudAccountForConfirmationAsync(confirmation);
        Assert.Equal(1, backend.SignOutCalls);
        Assert.Null(model.CurrentUser);
        Assert.False(mode.IsCloudMode);
    }

    [Fact]
    public async Task NoUserSignOutConfirmationCannotSignOutNewAccount()
    {
        var backend = new FakeBackendSessionService();
        var model = CreateViewModel(backend, dataMode: new FakeDataMode());
        var confirmation = model.CaptureCloudSignOutConfirmation();
        ApplyCurrentUser(model, CreateUser());
        await model.SignOutCloudAccountForConfirmationAsync(confirmation);
        Assert.Equal(0, backend.SignOutCalls);
    }

    [Fact]
    public async Task BillingContactCurrentConfirmationCompletesNormally()
    {
        var backend = new FakeBackendSessionService();
        var model = CreateViewModel(backend);
        ApplyCurrentUser(model, CreateUser());
        backend.BillingContactResult.SetResult(CreateUser());
        await model.UpdateBillingContactAsync("verified@example.com", model.CaptureCloudAccountOperation());
        Assert.Equal(1, backend.BillingContactCalls);
        Assert.Equal("Billing email updated.", model.IdentityStatus);
        Assert.False(model.IsBillingBusy);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BillingContactLateCompletionCannotOverwriteNewAccount(bool fails)
    {
        var backend = new FakeBackendSessionService();
        var model = CreateViewModel(backend);
        ApplyCurrentUser(model, CreateUser());
        var pending = model.UpdateBillingContactAsync("verified@example.com", model.CaptureCloudAccountOperation());
        backend.RaiseSessionChanged(BackendSessionChangeReason.Invalidated);
        ApplyCurrentUser(model, new AuthUserDto { Id = 99 });
        var status = model.IdentityStatus;
        if (fails) backend.BillingContactResult.SetException(new InvalidOperationException("Old account failure"));
        else backend.BillingContactResult.SetResult(CreateUser());
        await pending;
        Assert.Equal(99, model.CurrentUser?.Id);
        Assert.Equal(status, model.IdentityStatus);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OffboardingRejectsAccountChangeBeforeServiceDispatch(bool deletion)
    {
        var offboarding = new FakeOffboarding(Task.FromResult(new LocalCloudMigrationResult { Success = true }));
        var model = CreateViewModel(new FakeBackendSessionService(), dataMode: new FakeDataMode(), offboarding: offboarding);
        ApplyCurrentUser(model, CreateUser());
        SetCloudAccountResolving(model, false);
        RefreshWorkspaceDataModeStatus(model);
        var account = model.CaptureCloudAccountOperation();
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.IsBillingBusy) && model.IsBillingBusy)
                ApplyCurrentUser(model, new AuthUserDto { Id = 99 });
        };
        Assert.False(await (deletion ? model.SaveCloudWorkspacesLocallyForAccountDeletionAsync(account)
            : model.SaveCloudWorkspacesLocallyForAccountAsync(account)));
        Assert.Equal(0, offboarding.Calls);
        Assert.Equal(99, model.CurrentUser?.Id);
        Assert.False(model.IsBillingBusy);
    }

    [Fact]
    public async Task LocalModeConfirmationCannotActOnReplacementAccount()
    {
        var offboarding = new FakeOffboarding(Task.FromResult(new LocalCloudMigrationResult { Success = true }));
        var model = CreateViewModel(new FakeBackendSessionService(), offboarding: offboarding);
        ApplyCurrentUser(model, CreateUser());
        var original = model.CaptureCloudAccountOperation();
        ApplyCurrentUser(model, new AuthUserDto { Id = 99 });
        Assert.False(await model.SaveCloudWorkspacesLocallyForAccountAsync(original));
        Assert.False(await model.SaveCloudWorkspacesLocallyForAccountAsync(null));
        Assert.Equal(0, offboarding.Calls);
    }

    [Fact]
    public async Task OffboardingInvalidationKeepsAccountActionsBlockedAndRejectsSameAccountReauthentication()
    {
        var backend = new FakeBackendSessionService();
        var response = new TaskCompletionSource<LocalCloudMigrationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = CreateViewModel(backend, offboarding: new FakeOffboarding(response.Task));
        ApplyCurrentUser(model, CreateUser());
        SetCloudAccountResolving(model, false);
        var originalAccount = model.CaptureCloudAccountOperation();
        var pending = model.SaveCloudWorkspacesLocallyForAccountDeletionAsync(originalAccount);
        backend.RaiseSessionChanged(BackendSessionChangeReason.Invalidated);
        Assert.True(model.IsBillingBusy);
        Assert.False(model.SignInGoogleCloudWorkspaceCommand.CanExecute(null));
        ApplyCurrentUser(model, CreateUser());
        response.SetResult(new LocalCloudMigrationResult { Success = true });
        Assert.False(await pending);
        Assert.False(model.IsBillingBusy);
        Assert.Null(await model.DeleteCloudAccountAsync("DELETE", true, originalAccount));
        Assert.Equal(0, backend.DeletionCalls);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AccountDeletionFencesLateResultsAndKeepsActionsBlocked(bool fails, bool replaceAccount)
    {
        var backend = new FakeBackendSessionService();
        var mode = new FakeDataMode();
        var model = CreateViewModel(backend, dataMode: mode);
        ApplyCurrentUser(model, CreateUser());
        SetCloudAccountResolving(model, false);
        var originalAccount = model.CaptureCloudAccountOperation();
        var pending = model.DeleteCloudAccountAsync("DELETE", false);
        Assert.True(model.IsBillingBusy);
        Assert.Null(await model.DeleteCloudAccountAsync("DELETE", false));
        Assert.Equal(1, backend.DeletionCalls);
        backend.RaiseSessionChanged(BackendSessionChangeReason.Invalidated);
        Assert.True(model.IsBillingBusy);
        Assert.False(model.SignInGoogleCloudWorkspaceCommand.CanExecute(null));
        // Even direct command invocation cannot bypass the operation fence.
        await ((IAsyncRelayCommand)model.SignInGoogleCloudWorkspaceCommand).ExecuteAsync(null);
        Assert.False(backend.GoogleSignInStarted.Task.IsCompleted);
        if (replaceAccount) ApplyCurrentUser(model, new AuthUserDto { Id = 99 });
        var message = model.BillingActionMessage;
        if (fails) backend.DeletionResult.SetException(new InvalidOperationException("Old account failure"));
        else backend.DeletionResult.SetResult(new(true, "Deleted", null, []));
        await pending;
        Assert.False(model.CanPresentCloudAccountDeletionResult(originalAccount));
        Assert.Equal(replaceAccount ? 99 : (int?)null, model.CurrentUser?.Id);
        Assert.Equal(message, model.BillingActionMessage);
        Assert.Equal(0, mode.ModeChanges);
        Assert.False(model.IsBillingBusy);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AccountDeletionNormalCompletionAndFailureReleaseFence(bool fails)
    {
        var backend = new FakeBackendSessionService();
        var mode = new FakeDataMode();
        var model = CreateViewModel(backend, dataMode: mode);
        ApplyCurrentUser(model, CreateUser());
        var originalAccount = model.CaptureCloudAccountOperation();
        var pending = model.DeleteCloudAccountAsync("DELETE", false);
        if (fails) backend.DeletionResult.SetException(new InvalidOperationException("Test failure"));
        else backend.DeletionResult.SetResult(new(true, "Deleted", null, []));
        await pending;
        Assert.Equal(!fails, model.CanPresentCloudAccountDeletionResult(originalAccount));
        Assert.Equal(fails ? 7 : (int?)null, model.CurrentUser?.Id);
        Assert.Equal(fails ? 0 : 1, mode.ModeChanges);
        Assert.False(model.IsBillingBusy);
    }

    [Fact]
    public async Task ConfirmedDeletionSessionEventDoesNotAbandonLocalCleanup()
    {
        var backend = new FakeBackendSessionService();
        var mode = new FakeDataMode();
        var model = CreateViewModel(backend, dataMode: mode);
        ApplyCurrentUser(model, CreateUser());
        var originalAccount = model.CaptureCloudAccountOperation();
        var pending = model.DeleteCloudAccountAsync("DELETE", false);
        backend.RaiseSessionChanged(BackendSessionChangeReason.AccountDeleted);
        Assert.True(model.IsBillingBusy);
        backend.DeletionResult.SetResult(new(true, "Deleted", null, []));
        await pending;
        Assert.Null(model.CurrentUser);
        Assert.Equal(1, mode.ModeChanges);
        Assert.False(model.IsBillingBusy);
        Assert.True(model.CanPresentCloudAccountDeletionResult(originalAccount));
    }

    [Fact]
    public async Task UnconfirmedDeletionKeepsAccountAndMode()
    {
        var backend = new FakeBackendSessionService();
        var mode = new FakeDataMode();
        var model = CreateViewModel(backend, dataMode: mode);
        ApplyCurrentUser(model, CreateUser());
        var pending = model.DeleteCloudAccountAsync("DELETE", false);
        backend.DeletionResult.SetResult(new(false, "Deletion was not completed", null, []));
        await pending;
        Assert.Equal(7, model.CurrentUser?.Id);
        Assert.Equal(0, mode.ModeChanges);
        Assert.Equal("Deletion was not completed", model.BillingActionMessage);
        Assert.False(model.IsBillingBusy);
    }

    [Fact]
    public async Task AccountDeletionDoesNotClearReplacementDuringLocalHandoff()
    {
        var backend = new FakeBackendSessionService();
        var mode = new FakeDataMode { Handoff = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var model = CreateViewModel(backend, dataMode: mode);
        ApplyCurrentUser(model, CreateUser());
        var pending = model.DeleteCloudAccountAsync("DELETE", false);
        backend.DeletionResult.SetResult(new(true, "Deleted", null, []));
        await mode.HandoffStarted.Task;
        Assert.True(model.IsBillingBusy);
        ApplyCurrentUser(model, new AuthUserDto { Id = 99 });
        mode.Handoff.SetResult();
        await pending;
        Assert.Equal(99, model.CurrentUser?.Id);
        Assert.DoesNotContain("Cloud account deleted", model.BillingActionMessage);
    }

    [Fact]
    public async Task SignOutInvalidationDoesNotReleaseFenceBeforeRemoteRequestEnds()
    {
        var backend = new FakeBackendSessionService();
        var mode = new FakeDataMode();
        var model = CreateViewModel(backend, dataMode: mode);
        ApplyCurrentUser(model, CreateUser());
        var pending = ((IAsyncRelayCommand)model.SignOutCloudAccountCommand).ExecuteAsync(null);
        backend.RaiseSessionChanged(BackendSessionChangeReason.SignedOut);
        Assert.True(model.IsBillingBusy);
        Assert.False(model.SignInGoogleCloudWorkspaceCommand.CanExecute(null));
        backend.SignOutResult.SetResult();
        await pending;
        Assert.Null(model.CurrentUser);
        Assert.False(model.IsBillingBusy);
        Assert.Equal(1, mode.ModeChanges);
    }

    [Fact]
    public void SignedOutSectionsExplainCloudAccessWithoutOfferingDeletion()
    {
        var viewModel = CreateViewModel(new FakeBackendSessionService());
        SetCloudAccountResolving(viewModel, false);
        Assert.False(viewModel.ShowPlanPlaceholder);
        Assert.True(viewModel.ShowSignedOutPlanPreview);
        Assert.True(viewModel.ShowUsagePlaceholder);
        Assert.True(viewModel.ShowPlaceholderSignInAction);
        Assert.False(viewModel.ShowAccountDeletionCard);
        Assert.Contains("Upgrading is optional", viewModel.SignedOutPlanExplanation);
        Assert.Contains("does not upload your local data", viewModel.SignedOutPlanExplanation);
        Assert.Contains("explicitly choose to move it to cloud", viewModel.SignedOutPlanExplanation);
        Assert.Contains("Local data is not counted", viewModel.UsagePlaceholderDescription);
    }

    [Fact]
    public void LoadingSectionsExplainWaitingAndDoNotOfferAnotherSignIn()
    {
        var viewModel = CreateViewModel(new FakeBackendSessionService());
        SetCloudAccountResolving(viewModel, false);
        var changes = new List<string?>();
        viewModel.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        SetCloudAccountResolving(viewModel, true);
        Assert.True(viewModel.ShowPlanPlaceholder);
        Assert.True(viewModel.ShowUsagePlaceholder);
        Assert.False(viewModel.ShowPlaceholderSignInAction);
        Assert.Equal("Checking cloud plan", viewModel.PlanPlaceholderTitle);
        Assert.Equal("Checking cloud usage", viewModel.UsagePlaceholderTitle);
        Assert.Contains(nameof(viewModel.PlanPlaceholderTitle), changes);
        Assert.Contains(nameof(viewModel.UsagePlaceholderDescription), changes);
        SetCloudAccountResolving(viewModel, false);
        Assert.True(viewModel.ShowPlaceholderSignInAction);
    }

    [Theory]
    [InlineData(SettingsBillingPresentationMode.Active, false)]
    [InlineData(SettingsBillingPresentationMode.Locked, true)]
    [InlineData(SettingsBillingPresentationMode.Unavailable, true)]
    [InlineData(SettingsBillingPresentationMode.EnvironmentAccessDenied, true)]
    [InlineData(SettingsBillingPresentationMode.CloudOpen, false)]
    public void SignedInSectionsRetainPlanDiagnosticsAndExplainUnavailableUsage(SettingsBillingPresentationMode mode, bool usagePlaceholder)
    {
        var viewModel = CreateViewModel(new FakeBackendSessionService());
        ApplyCurrentUser(viewModel, CreateUser());
        SetCloudAccountResolving(viewModel, false);
        typeof(AccountPlanViewModel).GetProperty(nameof(viewModel.BillingPresentationMode))!.SetValue(viewModel, mode);
        Assert.Equal(mode == SettingsBillingPresentationMode.EnvironmentAccessDenied, viewModel.ShowPlanPlaceholder);
        Assert.Equal(mode != SettingsBillingPresentationMode.CloudOpen, viewModel.ShowCommerce);
        Assert.Equal(viewModel.ShowCommerce ? "Account & plan" : "Account", viewModel.AccountTitle);
        Assert.Equal(usagePlaceholder, viewModel.ShowUsagePlaceholder);
        Assert.False(viewModel.ShowPlaceholderSignInAction);
        Assert.True(viewModel.ShowAccountDeletionCard);
        if (mode == SettingsBillingPresentationMode.EnvironmentAccessDenied)
        {
            Assert.Equal("Plan unavailable in this environment", viewModel.PlanPlaceholderTitle);
            Assert.Equal("Usage unavailable in this environment", viewModel.UsagePlaceholderTitle);
            Assert.False(viewModel.ShowUsagePlanStatusAction);
        }
        if (mode == SettingsBillingPresentationMode.CloudOpen)
        {
            Assert.False(viewModel.ShowUsagePlanStatusAction);
            Assert.Contains("Billing is disabled", viewModel.UsagePlaceholderDescription);
        }
    }

    [Theory]
    [InlineData(BackendSessionChangeReason.SignedOut)]
    [InlineData(BackendSessionChangeReason.Invalidated)]
    [InlineData(BackendSessionChangeReason.EnvironmentAccessDenied)]
    public void SessionLossClearsAccountAndDisablesProtectedActions(BackendSessionChangeReason reason)
    {
        var backend = new FakeBackendSessionService();
        var viewModel = CreateViewModel(backend);
        ApplyCurrentUser(viewModel, CreateUser());
        SetCloudAccountResolving(viewModel, false);

        backend.RaiseSessionChanged(reason);

        Assert.Null(viewModel.CurrentUser);
        Assert.Empty(viewModel.LinkedIdentities);
        Assert.Empty(viewModel.LinkedIdentityItems);
        Assert.Empty(viewModel.VerifiedBillingEmailOptions);
        Assert.Equal("Not set", viewModel.BillingEmailText);
        Assert.False(viewModel.ManageBillingCommand.CanExecute(null));
        Assert.False(viewModel.LinkGoogleIdentityCommand.CanExecute(null));
        Assert.False(viewModel.CanDeleteCloudAccount);
        Assert.False(viewModel.IsCloudAccountResolving);
        Assert.False(viewModel.IsBillingBusy);
        Assert.False(viewModel.ShowActiveBillingCard);
        Assert.Equal(reason == BackendSessionChangeReason.EnvironmentAccessDenied, viewModel.ShowEnvironmentAccessDeniedCard);
        if (reason == BackendSessionChangeReason.EnvironmentAccessDenied)
        {
            Assert.True(viewModel.ShowPlanPlaceholder);
            Assert.True(viewModel.ShowUsagePlaceholder);
            Assert.Contains("restricted to approved testers", viewModel.PlanPlaceholderDescription);
            Assert.Contains("upgrading does not grant access", viewModel.PlanPlaceholderDescription);
            Assert.Contains("without access to this environment", viewModel.UsagePlaceholderDescription);
            Assert.False(viewModel.ShowPlaceholderSignInAction);
        }
    }

    [Fact]
    public void TokenRefreshDoesNotClearAccount()
    {
        var backend = new FakeBackendSessionService();
        var viewModel = CreateViewModel(backend);
        ApplyCurrentUser(viewModel, CreateUser());
        backend.RaiseSessionChanged(BackendSessionChangeReason.TokenRefreshed);
        Assert.Equal(7, viewModel.CurrentUser?.Id);
        Assert.Equal(2, viewModel.LinkedIdentities.Count);
    }

    [Fact]
    public async Task WorkerSessionLossDispatchesProjectionClearingToUiContext()
    {
        var backend = new FakeBackendSessionService();
        var viewModel = CreateViewModel(backend);
        ApplyCurrentUser(viewModel, CreateUser());
        var context = new QueuedContext();
        typeof(AccountPlanViewModel).GetField("_uiContext", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(viewModel, context);
        await Task.Run(() => backend.RaiseSessionChanged(BackendSessionChangeReason.Invalidated));
        Assert.NotNull(viewModel.CurrentUser);
        Assert.Single(context.Callbacks);
        context.Drain();
        Assert.Null(viewModel.CurrentUser);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SessionLossFencesLateIdentityLinkResultOrError(bool fails)
    {
        var backend = new FakeBackendSessionService();
        var viewModel = CreateViewModel(backend);
        ApplyCurrentUser(viewModel, CreateUser());
        var pending = ((IAsyncRelayCommand)viewModel.LinkGoogleIdentityCommand).ExecuteAsync(null);
        backend.RaiseSessionChanged(BackendSessionChangeReason.Invalidated);
        var message = viewModel.IdentityStatus;
        if (fails) backend.GoogleLinkResult.SetException(new InvalidOperationException("Old account error"));
        else backend.GoogleLinkResult.SetResult(new IdentityLinkResponseDto { User = CreateUser(), Result = "linked" });
        await pending;
        Assert.Null(viewModel.CurrentUser);
        Assert.Equal(message, viewModel.IdentityStatus);
    }

    private sealed class QueuedContext : SynchronizationContext
    {
        public List<Action> Callbacks { get; } = [];
        public override void Post(SendOrPostCallback callback, object? state) => Callbacks.Add(() => callback(state));
        public void Drain() { foreach (var callback in Callbacks) callback(); }
    }

    [Fact]
    public async Task EarlyWorkerInvalidationWaitsForUiContextAndKeepsNewestReason()
    {
        var backend = new FakeBackendSessionService();
        var viewModel = CreateViewModel(backend);
        ApplyCurrentUser(viewModel, CreateUser());
        typeof(AccountPlanViewModel).GetField("_uiContext", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(viewModel, null);
        var notifications = 0;
        viewModel.PropertyChanged += (_, _) => notifications++;
        await Task.Run(() =>
        {
            backend.RaiseSessionChanged(BackendSessionChangeReason.Invalidated);
            backend.RaiseSessionChanged(BackendSessionChangeReason.EnvironmentAccessDenied);
        });
        Assert.Equal(0, notifications);
        Assert.NotNull(viewModel.CurrentUser);
        var original = SynchronizationContext.Current;
        var ui = new QueuedContext();
        try
        {
            SynchronizationContext.SetSynchronizationContext(ui);
            typeof(AccountPlanViewModel).GetMethod("CaptureUiContextAndApplyDeferredInvalidation", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(viewModel, null);
            Assert.Null(viewModel.CurrentUser);
            Assert.True(viewModel.ShowEnvironmentAccessDeniedCard);
            Assert.Empty(viewModel.LinkedIdentities);
        }
        finally { SynchronizationContext.SetSynchronizationContext(original); }
    }

    [Fact]
    public async Task ConstructorCapturesUiContextBeforeFirstInitialization()
    {
        var backend = new FakeBackendSessionService();
        var original = SynchronizationContext.Current;
        var ui = new QueuedContext();
        AccountPlanViewModel viewModel;
        try
        {
            SynchronizationContext.SetSynchronizationContext(ui);
            viewModel = CreateViewModel(backend);
        }
        finally { SynchronizationContext.SetSynchronizationContext(original); }
        ApplyCurrentUser(viewModel, CreateUser());
        await Task.Run(() => backend.RaiseSessionChanged(BackendSessionChangeReason.Invalidated));
        Assert.NotNull(viewModel.CurrentUser);
        Assert.Single(ui.Callbacks);
        ui.Drain();
        Assert.Null(viewModel.CurrentUser);
    }

    [Fact]
    public async Task SessionLossFencesLateSignInResponse()
    {
        var backend = new FakeBackendSessionService();
        var viewModel = CreateViewModel(backend);
        SetCloudAccountResolving(viewModel, false);
        var pending = ((IAsyncRelayCommand)viewModel.SignInGoogleCloudWorkspaceCommand).ExecuteAsync(null);
        await backend.GoogleSignInStarted.Task;
        backend.RaiseSessionChanged(BackendSessionChangeReason.Invalidated);
        backend.GoogleSignInResult.SetResult(new AuthSessionDto { User = CreateUser() });
        await pending;
        Assert.Null(viewModel.CurrentUser);
        Assert.False(viewModel.IsBillingBusy);
    }

    [Fact]
    public void InitialAccountResolution_HidesLocalWorkspaceActions()
    {
        var viewModel = CreateViewModel(new FakeBackendSessionService());

        Assert.True(viewModel.IsCloudAccountResolving);
        Assert.True(viewModel.ShowBillingResolvingCard);
        Assert.False(viewModel.ShowLocalBillingCard);
        Assert.False(viewModel.ShowCloudSignIn);
        Assert.Equal("Checking cloud workspace", viewModel.WorkspaceDataModeStatus);
    }

    [Fact]
    public void AuthenticatedResolution_ShowsFinishingStateUntilAccessSettles()
    {
        var viewModel = CreateViewModel(new FakeBackendSessionService());

        ApplyCurrentUser(viewModel, CreateUser());
        RefreshWorkspaceDataModeStatus(viewModel);

        Assert.True(viewModel.IsCloudAccountResolving);
        Assert.False(viewModel.ShowBillingResolvingCard);
        Assert.True(viewModel.ShowCloudBillingDetailsResolvingCard);
        Assert.False(viewModel.ShowUseCloudWorkspace);
        Assert.Equal("Finishing cloud sign-in", viewModel.WorkspaceDataModeStatus);

        SetCloudAccountResolving(viewModel, false);

        Assert.False(viewModel.IsCloudAccountResolving);
        Assert.False(viewModel.ShowCloudBillingDetailsResolvingCard);
    }

    [Fact]
    public async Task UnlinkCompletionCannotAdoptLaterSameAccountSession()
    {
        var backend = new FakeBackendSessionService();
        backend.AfterUnlinkCommit = () => backend.AuthenticationGeneration++;
        var model = CreateViewModel(backend);
        ApplyCurrentUser(model, CreateUser());
        var target = Assert.Single(model.LinkedIdentityItems, identity => identity.ProviderName == "Microsoft");
        var survivor = Assert.Single(model.LinkedIdentityItems, identity => identity.ProviderName == "Google");
        var pending = model.UnlinkIdentityAsync(target, survivor);
        backend.Reauthorization.SetResult("synthetic-grant");
        await backend.UnlinkStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        backend.UnlinkResult.SetResult(CreateUser(includeMicrosoft: false));
        await pending;
        Assert.Contains(model.LinkedIdentityItems, identity => identity.ProviderName == "Microsoft");
        Assert.NotEqual("Sign-in method removed.", model.IdentityStatus);
        Assert.False(model.IsBillingBusy);
    }

    [Fact]
    public async Task UnlinkIdentity_ExposesVerificationAndRemovalProgress()
    {
        var backend = new FakeBackendSessionService();
        var viewModel = CreateViewModel(backend);
        ApplyCurrentUser(viewModel, CreateUser());
        var target = Assert.Single(viewModel.LinkedIdentityItems, identity => identity.ProviderName == "Microsoft");
        var survivor = Assert.Single(viewModel.LinkedIdentityItems, identity => identity.ProviderName == "Google");

        var unlinkTask = viewModel.UnlinkIdentityAsync(target, survivor);

        Assert.True(viewModel.IsIdentityOperationInProgress);
        Assert.Equal("Verifying before removing Microsoft...", viewModel.IdentityOperationText);
        Assert.False(viewModel.IsIdentityStatusDismissible);

        backend.Reauthorization.SetResult("reauthorization-grant");
        await backend.UnlinkStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.True(viewModel.IsIdentityOperationInProgress);
        Assert.Equal("Unlinking Microsoft...", viewModel.IdentityOperationText);

        backend.UnlinkResult.SetResult(CreateUser(includeMicrosoft: false));
        await unlinkTask;

        Assert.False(viewModel.IsIdentityOperationInProgress);
        Assert.Equal(string.Empty, viewModel.IdentityOperationText);
        Assert.Equal("Sign-in method removed.", viewModel.IdentityStatus);
        Assert.Equal(1, backend.AuthenticationGeneration);
        Assert.DoesNotContain(viewModel.LinkedIdentityItems, identity => identity.ProviderName == "Microsoft");
    }

    [Fact]
    public async Task CancelCloudSignIn_ReenablesProviderCommandAndIgnoresLateProviderResult()
    {
        var backend = new FakeBackendSessionService();
        var viewModel = CreateViewModel(backend);
        SetCloudAccountResolving(viewModel, false);

        var signInCommand = Assert.IsAssignableFrom<IAsyncRelayCommand>(viewModel.SignInGoogleCloudWorkspaceCommand);
        var signInTask = signInCommand.ExecuteAsync(null);
        await backend.GoogleSignInStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.True(viewModel.IsBillingBusy);
        Assert.True(viewModel.IsCloudAccountResolving);
        Assert.True(viewModel.ShowCancelCloudSignIn);
        Assert.True(viewModel.CancelCloudSignInCommand.CanExecute(null));

        // Billing and account refreshes share the general busy flag. Completing one of those
        // must not hide recovery for the still-pending provider browser operation.
        SetBillingBusy(viewModel, false);
        Assert.True(viewModel.ShowCancelCloudSignIn);
        Assert.True(viewModel.CancelCloudSignInCommand.CanExecute(null));

        viewModel.CancelCloudSignInCommand.Execute(null);

        Assert.False(viewModel.IsBillingBusy);
        Assert.False(viewModel.IsCloudAccountResolving);
        Assert.False(viewModel.ShowCancelCloudSignIn);
        Assert.Equal("Sign-in canceled.", viewModel.BillingActionMessage);
        Assert.True(signInCommand.CanExecute(null));
        Assert.True(viewModel.SignInCloudWorkspaceCommand.CanExecute(null));
        Assert.True(viewModel.SignInAppleCloudWorkspaceCommand.CanExecute(null));

        backend.GoogleSignInResult.SetResult(new AuthSessionDto { User = CreateUser() });
        await signInTask;

        Assert.Null(viewModel.CurrentUser);
        Assert.False(viewModel.IsBillingBusy);
        Assert.False(viewModel.IsCloudAccountResolving);
    }

    [Fact]
    public void CloudDisabledInstallationDoesNotOfferSignInForUsage()
    {
        var viewModel = CreateViewModel(new FakeBackendSessionService(), cloudEnabled: false);
        SetCloudAccountResolving(viewModel, false);
        Assert.True(viewModel.ShowPlanPlaceholder);
        Assert.True(viewModel.ShowUsagePlaceholder);
        Assert.False(viewModel.ShowPlaceholderSignInAction);
        Assert.False(viewModel.ShowUsagePlanStatusAction);
        Assert.Contains("not enabled", viewModel.PlanPlaceholderDescription);
        Assert.Contains("not available", viewModel.UsagePlaceholderDescription);
    }

    [Fact]
    public void BrowserProvidersDoNotRequireMicrosoftClientConfiguration()
    {
        var model = CreateViewModel(new FakeBackendSessionService(), microsoftConfigured: false);
        SetCloudAccountResolving(model, false);
        Assert.True(model.ShowCloudSignIn);
        Assert.True(model.SignInGoogleCloudWorkspaceCommand.CanExecute(null));
        Assert.True(model.SignInAppleCloudWorkspaceCommand.CanExecute(null));
        Assert.False(model.SignInCloudWorkspaceCommand.CanExecute(null));
    }

    [Fact]
    public async Task LateUnlinkCannotClearReplacementOperationProgress()
    {
        var backend = new FakeBackendSessionService();
        var model = CreateViewModel(backend);
        ApplyCurrentUser(model, CreateUser());
        var target = Assert.Single(model.LinkedIdentityItems, item => item.ProviderName == "Microsoft");
        var survivor = Assert.Single(model.LinkedIdentityItems, item => item.ProviderName == "Google");
        var pending = model.UnlinkIdentityAsync(target, survivor);
        backend.RaiseSessionChanged(BackendSessionChangeReason.Invalidated);
        typeof(AccountPlanViewModel).GetProperty(nameof(model.IsIdentityOperationInProgress))!.SetValue(model, true);
        typeof(AccountPlanViewModel).GetProperty(nameof(model.IdentityOperationText))!.SetValue(model, "Replacement operation");
        SetBillingBusy(model, true);
        backend.Reauthorization.SetResult("old-grant");
        await pending;
        Assert.True(model.IsIdentityOperationInProgress);
        Assert.Equal("Replacement operation", model.IdentityOperationText);
        Assert.True(model.IsBillingBusy);
    }

    private static AccountPlanViewModel CreateViewModel(IBackendSessionService backend, bool cloudEnabled = true, IWorkspaceDataModeService? dataMode = null, ICloudToLocalOffboardingService? offboarding = null, bool microsoftConfigured = true, IClientBillingService? billing = null,
        KanbanTasker.Presentation.Services.IClientAccountDeletionService? deletion = null,
        IBillingCheckoutPresentation? returns = null, KanbanApiClient? regionalApi = null) =>
        new(
            Stub<ISettingsService>(),
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Graph:ClientId"] = microsoftConfigured ? "test-client" : null,
                    ["CloudWorkspace:Enabled"] = cloudEnabled.ToString(),
                    ["Backend:Scopes:0"] = microsoftConfigured ? "api://test/access_as_user" : null
                })
                .Build(),
            Stub<IGraphAuthService>(),
            billing ?? Stub<IClientBillingService>(),
            returns ?? Stub<IBillingCheckoutPresentation>(),
            Stub<IExternalAuthReturnCoordinator>(),
            backend,
            Stub<ICloudSessionReconciliationService>(),
            dataMode ?? Stub<IWorkspaceDataModeService>(),
            Stub<ILocalToCloudMigrationService>(),
            offboarding ?? Stub<ICloudToLocalOffboardingService>(),
            Stub<KanbanTasker.Presentation.Services.ICloudWorkspaceDiscoveryService>(), accountDeletion: deletion,
            regionalApiClient: regionalApi);

    private static void ApplyCurrentUser(AccountPlanViewModel viewModel, AuthUserDto user) =>
        typeof(AccountPlanViewModel)
            .GetMethod("ApplyCurrentUser", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(viewModel, [user]);

    private static void RefreshWorkspaceDataModeStatus(AccountPlanViewModel viewModel) =>
        typeof(AccountPlanViewModel)
            .GetMethod("RefreshWorkspaceDataModeStatus", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(viewModel, null);

    private static void SetCloudAccountResolving(AccountPlanViewModel viewModel, bool value) =>
        typeof(AccountPlanViewModel)
            .GetProperty(nameof(AccountPlanViewModel.IsCloudAccountResolving))!
            .SetValue(viewModel, value);

    private static void SetBillingBusy(AccountPlanViewModel viewModel, bool value) =>
        typeof(AccountPlanViewModel)
            .GetProperty(nameof(AccountPlanViewModel.IsBillingBusy))!
            .SetValue(viewModel, value);

    private static AuthUserDto CreateUser(bool includeMicrosoft = true)
    {
        var identities = new List<UserIdentityDto>
        {
            new()
            {
                Id = 2,
                Provider = "google",
                EmailVerified = true
            }
        };
        if (includeMicrosoft)
        {
            identities.Insert(0, new UserIdentityDto
            {
                Id = 1,
                Provider = "microsoft",
                EmailVerified = true
            });
        }

        return new AuthUserDto
        {
            Id = 7,
            CurrentIdentityId = 2,
            Identities = identities
        };
    }

    private static T Stub<T>() where T : class => DispatchProxy.Create<T, DefaultProxy>();

    public class DefaultProxy : DispatchProxy
    {
        public Func<MethodInfo, object?>? Handler { get; set; }
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (Handler is not null) return Handler(targetMethod!);
            var returnType = targetMethod?.ReturnType ?? typeof(void);
            if (returnType == typeof(void))
            {
                return null;
            }

            if (returnType == typeof(Task))
            {
                return Task.CompletedTask;
            }

            if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var resultType = returnType.GetGenericArguments()[0];
                var defaultValue = resultType.IsValueType ? Activator.CreateInstance(resultType) : null;
                return typeof(Task)
                    .GetMethod(nameof(Task.FromResult))!
                    .MakeGenericMethod(resultType)
                    .Invoke(null, [defaultValue]);
            }

            return returnType.IsValueType ? Activator.CreateInstance(returnType) : null;
        }
    }

    private sealed class FakeBackendSessionService : IBackendSessionService
    {
        public bool UsesServerSignIn { get; init; }
        public long AuthenticationGeneration { get; set; }
        public event EventHandler<BackendSessionChangedEventArgs>? SessionChanged;
        public void RaiseSessionChanged(BackendSessionChangeReason reason) => SessionChanged?.Invoke(this, new(reason));

        public TaskCompletionSource<string> Reauthorization { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public long? ReauthorizationGeneration { get; private set; }
        public Action? AfterUnlinkCommit { get; set; }
        public TaskCompletionSource<bool> UnlinkStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<AuthUserDto> UnlinkResult { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> GoogleSignInStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<AuthSessionDto> GoogleSignInResult { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<IdentityLinkResponseDto> GoogleLinkResult { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<AccountDeletionResultDto> DeletionResult { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SignOutResult { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int DeletionCalls { get; private set; }
        public int BillingContactCalls { get; private set; }
        public int SignOutCalls { get; private set; }
        public TaskCompletionSource<AuthUserDto> BillingContactResult { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public AuthUserDto? GetRememberedUser() => null;
        public Task<AuthSessionDto> SignInWithMicrosoftAsync(string microsoftAccessToken, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AuthSessionDto> SignInWithAppleAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AuthSessionDto> SignInWithGoogleAsync(CancellationToken cancellationToken = default)
        {
            GoogleSignInStarted.TrySetResult(true);
            return GoogleSignInResult.Task;
        }
        public Task<AuthSessionDto> CompleteAppleSignInAsync(string code, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AuthUserDto?> GetCurrentUserAsync(CancellationToken cancellationToken = default) => Task.FromResult<AuthUserDto?>(null);
        public Task<IdentityLinkResponseDto> LinkMicrosoftAsync(string microsoftAccessToken, CancellationToken cancellationToken = default, long? authenticationGeneration = null) => throw new NotSupportedException();
        public Task<IdentityLinkResponseDto> LinkAppleAsync(CancellationToken cancellationToken = default, long? authenticationGeneration = null) => throw new NotSupportedException();
        public Task<IdentityLinkResponseDto> LinkGoogleAsync(CancellationToken cancellationToken = default, long? authenticationGeneration = null) => GoogleLinkResult.Task;
        public Task<IdentityReauthorizationGrantDto> ReauthorizeIdentityUnlinkWithMicrosoftAsync(int identityId, string microsoftAccessToken, CancellationToken cancellationToken = default, long? authenticationGeneration = null) => throw new NotSupportedException();
        public Task<string> ReauthorizeIdentityUnlinkWithAppleAsync(int identityId, CancellationToken cancellationToken = default, long? authenticationGeneration = null) => throw new NotSupportedException();
        public Task<string> ReauthorizeIdentityUnlinkWithGoogleAsync(int identityId, CancellationToken cancellationToken = default, long? authenticationGeneration = null)
        {
            ReauthorizationGeneration = authenticationGeneration;
            return Reauthorization.Task;
        }

        public async Task<BackendIdentityUnlinkResult> UnlinkIdentityAsync(int identityId, string reauthorizationGrant, CancellationToken cancellationToken = default, long? authenticationGeneration = null)
        {
            var expectedGeneration = authenticationGeneration ?? AuthenticationGeneration;
            UnlinkStarted.TrySetResult(true);
            var user = await UnlinkResult.Task;
            if (AuthenticationGeneration != expectedGeneration) throw new OperationCanceledException("Synthetic replacement");
            var completion = new BackendIdentityUnlinkResult(user, ++AuthenticationGeneration);
            AfterUnlinkCommit?.Invoke();
            return completion;
        }

        public Task<AuthUserDto> UpdateBillingContactAsync(string email, CancellationToken cancellationToken = default, long? authenticationGeneration = null)
        {
            BillingContactCalls++;
            return BillingContactResult.Task;
        }
        public Task<AccountDeletionSummaryDto?> GetAccountDeletionSummaryAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AccountDeletionResultDto> DeleteAccountAsync(AccountDeletionRequestDto request, CancellationToken cancellationToken = default, long? authenticationGeneration = null)
        {
            DeletionCalls++;
            return DeletionResult.Task;
        }
        public Task SignOutAsync(CancellationToken cancellationToken = default)
        {
            SignOutCalls++;
            return SignOutResult.Task;
        }
    }

    private sealed class FakeOffboarding(Task<LocalCloudMigrationResult> result) : ICloudToLocalOffboardingService
    {
        public CloudOffboardingRecovery? GetLocalRecovery() => null;
        public Task<string>? RecoveryResult { get; init; }
        public int RecoveryCalls { get; private set; }
        public Task<string> RepairLocalRecoveryAsync(string confirmationToken, CancellationToken cancellationToken = default)
        {
            RecoveryCalls++;
            return RecoveryResult ?? throw new NotSupportedException();
        }
        public int Calls { get; private set; }
        public Func<Task>? BeforeSave { get; init; }
        public async Task<LocalCloudMigrationResult> SaveCloudWorkspacesLocallyAsync(CancellationToken cancellationToken = default, CloudOffboardingAccountContext? account = null)
        {
            Calls++;
            if (BeforeSave is not null) await BeforeSave();
            return await result;
        }
    }

    private sealed class FakeDataMode : IWorkspaceDataModeService
    {
        public event EventHandler? ModeChanged;
        public WorkspaceDataMode CurrentMode { get; private set; } = WorkspaceDataMode.Cloud;
        public bool IsCloudMode => CurrentMode == WorkspaceDataMode.Cloud;
        public int ModeChanges { get; private set; }
        public TaskCompletionSource? Handoff { get; init; }
        public TaskCompletionSource HandoffStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task SetModeAsync(WorkspaceDataMode mode)
        {
            ModeChanges++;
            HandoffStarted.TrySetResult();
            if (Handoff != null) await Handoff.Task;
            CurrentMode = mode;
            ModeChanged?.Invoke(this, EventArgs.Empty);
        }
        public string GetSelectedWorkspaceSettingKey() => "test";
    }
}
