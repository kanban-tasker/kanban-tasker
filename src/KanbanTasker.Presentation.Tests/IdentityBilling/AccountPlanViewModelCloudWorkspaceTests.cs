using System.Reflection;
using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.Billing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class AccountPlanViewModelCloudWorkspaceTests
{
    [Theory]
    [InlineData(null, "active", null, true)]
    [InlineData(null, "active", false, false)]
    [InlineData(true, "active", false, false)]
    [InlineData(true, "active", null, false)]
    [InlineData(true, "active", true, true)]
    [InlineData(false, "active", true, false)]
    [InlineData(false, "disabled", true, true)]
    [InlineData(true, "disabled", true, false)]
    [InlineData(false, "disabled", false, false)]
    public void ExplicitWorkspacePolicyWinsOverPlanName(bool? enabled, string state, bool? grant, bool expected)
    {
        var features = new Dictionary<string, object?>();
        if (grant.HasValue) features["workspace_access"] = grant.Value;
        var overview = new BillingOverviewDto([],
            new("example", "1", "free", state, null, false, null),
            new("example", "1", "free", state, features), null, BillingEnabled: enabled);
        Assert.Equal(expected, ClientBillingSnapshot.AllowsRemoteWorkspace(overview));
    }

    [Theory]
    [InlineData("free", true, false)]
    [InlineData("personal_monthly", false, true)]
    [InlineData(null, false, false)]
    public void ComparisonHighlightsOnlyTheAuthoritativeCurrentPlan(string? planCode, bool freeCurrent, bool personalCurrent)
    {
        var freeFactory = typeof(AccountPlanViewModel).GetMethod("CreateFreeCloudPlanComparison", BindingFlags.NonPublic | BindingFlags.Static)!;
        var personalFactory = typeof(AccountPlanViewModel).GetMethod("CreatePersonalPlanComparison", BindingFlags.NonPublic | BindingFlags.Static)!;
        var free = (AccountPlanViewModel.CloudBillingPlanDisplayItem)freeFactory.Invoke(null, [planCode, ActiveCloudSnapshot()])!;
        var personal = (AccountPlanViewModel.CloudBillingPlanDisplayItem)personalFactory.Invoke(null, [null, planCode, true])!;
        Assert.Equal(freeCurrent, free.ShowCurrentBadge);
        Assert.Equal(personalCurrent, personal.ShowCurrentBadge);
        Assert.Equal(6, free.Benefits.Count(item => !item.IsIncluded));
        Assert.Contains(free.Benefits, item => item.Text == "No Kora AI" && !item.IsIncluded);
        Assert.Contains(free.Benefits, item => item.Text == "Due reminders and notifications" && item.IsIncluded);
        Assert.All(personal.Benefits, item => Assert.True(item.IsIncluded));
        Assert.False(free.ShowCheckoutButton);
        Assert.Equal(!personalCurrent, personal.ShowCheckoutButton);
        Assert.False(personal.CheckoutAvailable); // No configured checkout is still fail-closed.
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CloudHandoffUsesAccountOwnedCommitAndLeavesModeLocalWhenCommitIsRejected(bool upload)
    {
        var commits = 0;
        var backend = SignedInBackend();
        var proxy = (ConfigurableProxy)(object)backend;
        var originalHandler = proxy.Handler;
        proxy.Handler = (method, args) =>
        {
            if (method.Name == nameof(IBackendSessionService.CommitAccountState))
            {
                commits++;
                Assert.Equal(7, args![0]);
                Assert.Equal(0L, args[1]);
                throw new ClientBillingAccountChangedException("Synthetic replacement at commit boundary");
            }
            return originalHandler(method, args);
        };
        var mode = new FakeWorkspaceDataModeService();
        var model = CreateViewModel(new FakeSettingsService(), mode, Billing(ActiveCloudSnapshot()), Reconciliation(),
            SuccessfulMigration(), Discovery(WorkspaceCatalogLoadResult.Available(upload ? [] : [new WorkspaceDto { Id = 41 }])), backend);
        await SignInAsync(model);
        await ((IAsyncRelayCommand)(upload ? model.SetUpCloudWorkspaceCommand : model.UseCloudWorkspaceCommand)).ExecuteAsync(null);
        Assert.Equal(1, commits);
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
        Assert.False(model.IsBillingBusy);
        Assert.False(model.IsCloudWorkspaceTransitionRunning);
    }

    [Theory]
    [InlineData("existing")]
    [InlineData("upload")]
    [InlineData("refresh")]
    public async Task CloudOperationRejectsBackendSessionReplacementBeforeUiNotification(string action)
    {
        long generation = 0;
        var block = false;
        var pending = new TaskCompletionSource<ClientBillingSnapshot>();
        var mode = new FakeWorkspaceDataModeService();
        var backend = Proxy<IBackendSessionService>((method, _) => method.Name switch
        {
            "get_AuthenticationGeneration" => generation,
            nameof(IBackendSessionService.SignInWithGoogleAsync) => Task.FromResult(new AuthSessionDto { User = new AuthUserDto { Id = 7 } }),
            nameof(IBackendSessionService.GetCurrentUserAsync) => Task.FromResult<AuthUserDto?>(new AuthUserDto { Id = 7 }),
            nameof(IBackendSessionService.GetRememberedUser) => new AuthUserDto { Id = 7 },
            _ => DefaultValue(method.ReturnType)
        });
        var billing = Proxy<IClientBillingService>((method, _) => method.Name is nameof(IClientBillingService.RefreshCloudAsync) or nameof(IClientBillingService.RefreshAsync)
            ? block ? pending.Task : Task.FromResult(ActiveCloudSnapshot()) : DefaultValue(method.ReturnType));
        var discoveryReads = 0;
        var model = CreateViewModel(new FakeSettingsService(), mode, billing, Reconciliation(),
            discovery: Proxy<ICloudWorkspaceDiscoveryService>((_, args) =>
            {
                discoveryReads++;
                Assert.Equal(new ClientBillingAccountContext(7, 0), args![1]);
                return Task.FromResult(WorkspaceCatalogLoadResult.Available(action == "upload" ? [] : [new WorkspaceDto { Id = 41 }]));
            }), backend: backend);
        await SignInAsync(model);
        var originalReads = discoveryReads;
        block = true;
        var command = action switch
        {
            "existing" => model.UseCloudWorkspaceCommand,
            "upload" => model.SetUpCloudWorkspaceCommand,
            _ => model.RefreshBillingStatusCommand
        };
        var operation = ((IAsyncRelayCommand)command).ExecuteAsync(null);
        generation++;
        pending.SetResult(ActiveCloudSnapshot());
        await operation;
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
        Assert.False(model.IsBillingBusy);
        Assert.Equal(originalReads, discoveryReads);
        Assert.NotEqual("Cloud workspace is active.", model.CloudActionMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignedOutBillingReturnFeedbackIsConsumedWithoutBackendRequests(bool cloudMode)
    {
        var mode = new FakeWorkspaceDataModeService();
        if (cloudMode) await mode.SetModeAsync(WorkspaceDataMode.Cloud);
        string? message = "Sign in to refresh your cloud billing status.";
        var returns = Proxy<IBillingCheckoutPresentation>((method, _) =>
        {
            if (method.Name != nameof(IBillingCheckoutReturnCoordinator.ConsumeStatusMessage)) return DefaultValue(method.ReturnType);
            var result = message;
            message = null;
            return result;
        });
        var billing = Proxy<IClientBillingService>((_, _) => throw new InvalidOperationException("Signed-out preview must not call Billing"));
        var model = CreateViewModel(new FakeSettingsService(), mode, billing, Reconciliation(),
            backend: Stub<IBackendSessionService>(), billingReturns: returns);
        await model.InitializeAsync();
        Assert.Equal("Sign in to refresh your cloud billing status.", model.BillingActionMessage);
        Assert.True(model.HasBillingActionMessage);
        Assert.Null(message);
        Assert.Null(model.CurrentUser);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignedOutRefreshNeverCallsBillingEvenWhenDeviceRetainsCloudMode(bool cloudMode)
    {
        var mode = new FakeWorkspaceDataModeService();
        if (cloudMode) await mode.SetModeAsync(WorkspaceDataMode.Cloud);
        var calls = 0;
        var billing = Proxy<IClientBillingService>((method, _) =>
        {
            if (typeof(Task).IsAssignableFrom(method.ReturnType)) calls++;
            return DefaultValue(method.ReturnType);
        });
        var model = CreateViewModel(new FakeSettingsService(), mode, billing, Reconciliation(), backend: Stub<IBackendSessionService>());
        await model.InitializeAsync();
        await ((IAsyncRelayCommand)model.RefreshBillingStatusCommand).ExecuteAsync(null);
        await model.InitializeAsync();
        Assert.Equal(0, calls);
        Assert.Null(model.CurrentUser);
        Assert.Equal(cloudMode, mode.IsCloudMode);
        Assert.False(model.ShowBillingManagement);
        if (cloudMode) Assert.Contains("Sign in again", model.BillingActionMessage);
    }

    [Theory]
    [InlineData("CloudWorkspace.SetupStartedAt")]
    [InlineData("CloudWorkspace.AccessReadyAt")]
    public async Task SignedOutLocalPreviewNeverRefreshesCloudBecauseOfHistoricalMarkers(string marker)
    {
        var settings = new FakeSettingsService();
        settings.Set(marker, "2026-09-13T00:00:00Z");
        var cloudCalls = 0;
        var billing = Proxy<IClientBillingService>((method, _) =>
        {
            if (method.Name is nameof(IClientBillingService.RefreshCloudAsync) or nameof(IClientBillingService.SyncLifecycleAsync)) cloudCalls++;
            return method.Name is nameof(IClientBillingService.RefreshCloudAsync) or nameof(IClientBillingService.RefreshAsync)
                ? Task.FromResult(ClientBillingSnapshot.LocalOpen()) : DefaultValue(method.ReturnType);
        });
        var model = CreateViewModel(settings, new FakeWorkspaceDataModeService(), billing, Reconciliation(), backend: Stub<IBackendSessionService>());
        await model.InitializeAsync();
        await model.InitializeAsync();
        Assert.Equal(0, cloudCalls);
        Assert.True(model.ShowSignedOutPlanPreview);
    }

    [Fact]
    public async Task SignInCancellationStopsWaitingForBillingAndPassesItsToken()
    {
        var pending = new TaskCompletionSource<ClientBillingSnapshot>();
        CancellationToken observed = default;
        var billing = Proxy<IClientBillingService>((method, args) =>
        {
            if (method.Name != nameof(IClientBillingService.RefreshCloudAsync)) return DefaultValue(method.ReturnType);
            observed = (CancellationToken)args![1]!;
            return pending.Task;
        });
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), billing, Reconciliation());
        var signIn = SignInAsync(model);
        Assert.True(observed.CanBeCanceled);
        model.CancelCloudSignInCommand.Execute(null);
        await signIn.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(observed.IsCancellationRequested);
        Assert.False(model.IsBillingBusy);
        pending.SetResult(ActiveCloudSnapshot());
        Assert.Contains("canceled", model.BillingActionMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedResumeFromCloudFallsBackToLocal(bool throws)
    {
        var mode = new FakeWorkspaceDataModeService();
        await mode.SetModeAsync(WorkspaceDataMode.Cloud);
        var migration = Proxy<ILocalToCloudMigrationService>((method, _) => method.Name switch
        {
            nameof(ILocalToCloudMigrationService.GetRecoveryAsync) => Task.FromResult(new CloudMigrationRecovery(CloudMigrationRecoveryState.ResumeAvailable, "Snapshot preserved.")),
            nameof(ILocalToCloudMigrationService.UploadAsync) => throws
                ? Task.FromException<LocalCloudMigrationResult>(new IOException("Synthetic interruption"))
                : Task.FromResult(new LocalCloudMigrationResult { Success = false, Message = "Resume required." }),
            _ => DefaultValue(method.ReturnType)
        });
        var model = CreateViewModel(new FakeSettingsService(), mode, Billing(ActiveCloudSnapshot()), Reconciliation(), migration);
        await SignInAsync(model);
        await InvokeSetUpCloudWorkspaceAsync(model);
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
        Assert.False(model.IsCloudWorkspaceTransitionRunning);
        Assert.True(model.HasPendingCloudMigration);
    }

    [Fact]
    public async Task CompletedMoveDoesNotUndoCloudHandoffWhenOnlyBillingRefreshFails()
    {
        var mode = new FakeWorkspaceDataModeService();
        var billing = Proxy<IClientBillingService>((method, _) => method.Name == nameof(IClientBillingService.RefreshCloudAsync)
            ? mode.IsCloudMode ? Task.FromException<ClientBillingSnapshot>(new HttpRequestException("Synthetic billing outage"))
                : Task.FromResult(ActiveCloudSnapshot()) : DefaultValue(method.ReturnType));
        var model = CreateViewModel(new FakeSettingsService(), mode, billing, Reconciliation(), SuccessfulMigration(), Discovery(WorkspaceCatalogLoadResult.Available([])));
        await SignInAsync(model);
        await InvokeSetUpCloudWorkspaceAsync(model);
        Assert.True(mode.IsCloudMode);
        Assert.Contains("move completed", model.CloudActionMessage);
        Assert.False(model.IsCloudWorkspaceTransitionRunning);
    }

    [Fact]
    public async Task MissingPersonalNeverOffersAnotherSubscriptionAsPersonal()
    {
        var other = new BillingPlanOption(new("team", "Team", null, "month", "USD", 1999, null),
            "team", "Team", "month", "$19.99", "Team-only feature", "Buy Team", true, false, 0, true);
        var snapshot = ActiveCloudSnapshot() with { SubscriptionPlans = [other] };
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), Billing(snapshot), Reconciliation());
        await SignInAsync(model);
        var card = Assert.Single(model.DisplayedPlanComparisonPlans, item => item.PlanCode == "personal_monthly");
        Assert.Null(card.CheckoutPlan);
        Assert.False(card.CheckoutAvailable);
        Assert.Equal("Current pricing unavailable", card.PriceText);
        Assert.DoesNotContain("Team-only feature", card.BenefitLines);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task MissingCurrentPriceDisablesCardAndDirectCheckout(string price)
    {
        var calls = 0;
        var plan = new BillingPlanOption(new("personal_monthly", "Personal", null, "month", "USD", 799, null),
            "personal_monthly", "Personal", "month", price, "", "Upgrade", true, false, 0, true);
        var snapshot = ActiveCloudSnapshot() with { SubscriptionPlans = [plan] };
        var billing = Proxy<IClientBillingService>((method, _) =>
        {
            if (method.Name == nameof(IClientBillingService.StartCheckoutAsync)) calls++;
            return method.Name is nameof(IClientBillingService.RefreshCloudAsync) or nameof(IClientBillingService.RefreshAsync)
                ? Task.FromResult(snapshot) : DefaultValue(method.ReturnType);
        });
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), billing, Reconciliation());
        await SignInAsync(model);
        var card = Assert.Single(model.DisplayedPlanComparisonPlans, item => item.PlanCode == "personal_monthly");
        Assert.Equal("Current pricing unavailable", card.PriceText);
        Assert.False(card.CheckoutAvailable);
        Assert.Null(card.CheckoutPlan);
        Assert.False(model.StartBillingCheckoutCommand.CanExecute(plan));
        await model.StartBillingCheckoutCommand.ExecuteAsync(plan);
        Assert.Equal(0, calls);
        Assert.Contains("Current pricing is unavailable", model.BillingActionMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptedHandoffRestoresLocalModeEvenWhenSessionIsStale(bool invalidateSession)
    {
        var mode = new FakeWorkspaceDataModeService();
        var migration = Proxy<ILocalToCloudMigrationService>((method, _) => method.Name switch
        {
            nameof(ILocalToCloudMigrationService.AnalyzeAsync) => Task.FromResult(new LocalCloudMigrationAnalysis()),
            nameof(ILocalToCloudMigrationService.UploadAsync) => Task.FromResult(new LocalCloudMigrationResult { Success = true }),
            _ => DefaultValue(method.ReturnType)
        });
        var model = CreateViewModel(new FakeSettingsService(), mode, Billing(ActiveCloudSnapshot()), Reconciliation(),
            migration, Discovery(WorkspaceCatalogLoadResult.Available([])));
        await SignInAsync(model);
        mode.ModeChanged += (_, _) =>
        {
            if (!mode.IsCloudMode) return;
            if (invalidateSession)
                typeof(AccountPlanViewModel).GetMethod("BackendSessionChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(model, [null, new BackendSessionChangedEventArgs(BackendSessionChangeReason.Invalidated)]);
            else ApplyCurrentUser(model, 99);
        };
        await ((IAsyncRelayCommand)model.SetUpCloudWorkspaceCommand).ExecuteAsync(null);
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
        Assert.False(model.IsCloudWorkspaceTransitionRunning);
        Assert.False(model.IsBillingBusy);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task LocalModeSurvivesAccountAndBillingOutages(bool signedIn, bool timeout)
    {
        Exception Failure() => timeout ? new TaskCanceledException("Synthetic timeout") : new HttpRequestException("Synthetic backend unavailable");
        var backend = Proxy<IBackendSessionService>((method, _) => method.Name == nameof(IBackendSessionService.GetCurrentUserAsync)
            ? signedIn ? Task.FromResult<AuthUserDto?>(new AuthUserDto { Id = 7 }) : Task.FromException<AuthUserDto?>(Failure())
            : DefaultValue(method.ReturnType));
        var billing = Proxy<IClientBillingService>((method, _) => method.Name switch
        {
            nameof(IClientBillingService.RefreshAsync) or nameof(IClientBillingService.RefreshCloudAsync) => Task.FromException<ClientBillingSnapshot>(Failure()),
            nameof(IClientBillingService.SyncLifecycleAsync) => Task.FromException<BillingLifecycleSyncResponseDto?>(Failure()),
            _ => DefaultValue(method.ReturnType)
        });
        var mode = new FakeWorkspaceDataModeService();
        var model = CreateViewModel(new FakeSettingsService(), mode, billing, Reconciliation(), backend: backend);
        await model.InitializeAsync();
        await model.InitializeAsync(); // Explicit refresh is safe too.
        await model.EnsureInitializedAsync(); // Reopening does not replay a faulted task.
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
        Assert.False(model.IsBillingBusy);
        Assert.False(model.IsCloudAccountResolving);
        Assert.False(model.IsCloudWorkspaceTransitionRunning);
        Assert.Equal(signedIn ? 7 : (int?)null, model.CurrentUser?.Id);
        Assert.Equal(!signedIn, model.ShowSignedOutPlanPreview);
        if (signedIn) Assert.True(model.ShowUnavailableBillingCard);
        else Assert.Equal(2, model.DisplayedPlanComparisonPlans.Count);
        Assert.All(model.DisplayedPlanComparisonPlans, plan => Assert.False(plan.CheckoutAvailable));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task BillingActionsDiscardPreviousAccountCompletion(bool checkout, bool fails)
    {
        var response = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var billing = Proxy<IClientBillingService>((method, _) =>
        {
            if (method.Name is nameof(IClientBillingService.OpenPortalAsync) or nameof(IClientBillingService.StartCheckoutAsync))
            {
                calls++;
                return response.Task;
            }
            return method.Name is nameof(IClientBillingService.RefreshCloudAsync) or nameof(IClientBillingService.RefreshAsync)
                ? Task.FromResult(ActiveCloudSnapshot()) : DefaultValue(method.ReturnType);
        });
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), billing, Reconciliation());
        await SignInAsync(model);
        typeof(AccountPlanViewModel).GetProperty(nameof(model.ShowBillingManagement))!.SetValue(model, true);
        var plan = new BillingPlanOption(new("personal_monthly", "Personal", null, "month", "USD", 799, null),
            "personal_monthly", "Personal", "month", "$7.99", "", "Upgrade", true, false, 0, true);
        var pending = checkout ? model.StartBillingCheckoutCommand.ExecuteAsync(plan) : ((IAsyncRelayCommand)model.ManageBillingCommand).ExecuteAsync(null);
        Assert.Equal(1, calls);
        ApplyCurrentUser(model, 99);
        var message = model.BillingActionMessage;
        if (fails) response.SetException(new InvalidOperationException("Old billing failure"));
        else response.SetResult("Billing portal opened for previous account");
        await pending;
        Assert.Equal(message, model.BillingActionMessage);
        Assert.True(model.IsBillingBusy); // The old completion must not release a replacement operation.
        Assert.Equal(99, model.CurrentUser?.Id);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task CheckoutRunningFeedbackCoversTheDelayAndClearsOnSuccessOrFailure(bool fails, bool creditPack)
    {
        var response = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        BillingPlanOption? dispatchedPlan = null;
        var billing = Proxy<IClientBillingService>((method, args) =>
        {
            if (method.Name == nameof(IClientBillingService.StartCheckoutAsync))
            {
                calls++;
                dispatchedPlan = (BillingPlanOption)args![0]!;
                return response.Task;
            }
            return method.Name is nameof(IClientBillingService.RefreshCloudAsync) or nameof(IClientBillingService.RefreshAsync)
                ? Task.FromResult(ActiveCloudSnapshot()) : DefaultValue(method.ReturnType);
        });
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), billing, Reconciliation());
        await SignInAsync(model);
        var code = creditPack ? "credits_100" : "personal_monthly";
        await model.RefreshRegionalAvailabilityAsync();
        var plan = new BillingPlanOption(new(code, "Checkout option", null, "month", "USD", 799, null),
            code, "Checkout option", "month", "$7.99", "", "Buy", !creditPack, creditPack, creditPack ? 100 : 0, true);
        var otherPack = plan with { PlanCode = "other_pack" };
        var command = model.StartBillingCheckoutCommand;
        var runningChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        command.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(command.IsRunning) && !command.IsRunning)
                runningChanged.TrySetResult();
        };

        Assert.False(command.IsRunning);
        Assert.Null(model.OpeningCheckoutPlan);
        Assert.False(model.IsOpeningCheckoutFor(null));
        Assert.True(command.CanExecute(plan));
        var pending = command.ExecuteAsync(plan);
        Assert.Equal(1, calls);
        Assert.Same(plan, dispatchedPlan);
        Assert.Same(plan, model.OpeningCheckoutPlan);
        Assert.True(model.IsOpeningCheckoutFor(plan));
        Assert.False(model.IsOpeningCheckoutFor(otherPack));
        Assert.False(command.CanExecute(otherPack));
        Assert.True(command.IsRunning);
        Assert.False(command.CanExecute(plan));
        Assert.True(model.IsBillingBusy);

        if (fails) response.SetException(new InvalidOperationException("Synthetic checkout unavailable"));
        else response.SetResult("Checkout opened");
        await pending;
        await runningChanged.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(command.IsRunning);
        Assert.Null(model.OpeningCheckoutPlan);
        Assert.False(model.IsOpeningCheckoutFor(plan));
        Assert.False(model.IsBillingBusy);
        Assert.True(command.CanExecute(plan));
        Assert.Equal(1, calls);
        Assert.Contains(fails ? "Synthetic checkout unavailable" : "Checkout opened", model.BillingActionMessage);
    }

    [Theory]
    [InlineData("refresh", false)]
    [InlineData("checkout", false)]
    [InlineData("portal", false)]
    [InlineData("refresh", true)]
    [InlineData("checkout", true)]
    [InlineData("portal", true)]
    public async Task BillingActionsCarryInitiatingBackendOwnerAcrossBusyNotification(string action, bool rejectedOwner)
    {
        long generation = 41;
        var accountId = 7;
        var backend = Proxy<IBackendSessionService>((method, _) => method.Name switch
        {
            "get_AuthenticationGeneration" => generation,
            nameof(IBackendSessionService.GetRememberedUser) => new AuthUserDto { Id = accountId },
            _ => DefaultValue(method.ReturnType)
        });
        var owners = new List<ClientBillingAccountContext?>();
        AccountPlanViewModel? currentModel = null;
        var billing = Proxy<IClientBillingService>((method, args) =>
        {
            owners.Add(args?.LastOrDefault() as ClientBillingAccountContext);
            if (rejectedOwner)
            {
                typeof(AccountPlanViewModel).GetProperty(nameof(currentModel.BillingActionMessage))!
                    .SetValue(currentModel, "Current account feedback");
                throw new ClientBillingAccountChangedException("Old operation rejected");
            }
            return method.Name switch
            {
                nameof(IClientBillingService.RefreshCloudAsync) => Task.FromResult(ActiveCloudSnapshot()),
                nameof(IClientBillingService.OpenPortalAsync) or nameof(IClientBillingService.StartCheckoutAsync) => Task.FromResult("Opened"),
                _ => DefaultValue(method.ReturnType)
            };
        });
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), billing, Reconciliation(), backend: backend);
        currentModel = model;
        ApplyCurrentUser(model);
        typeof(AccountPlanViewModel).GetProperty(nameof(model.IsCloudAccountResolving))!.SetValue(model, false);
        typeof(AccountPlanViewModel).GetMethod("ApplyBillingSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(model, [ActiveCloudSnapshot(), true]);
        typeof(AccountPlanViewModel).GetProperty(nameof(model.ShowBillingManagement))!.SetValue(model, true);
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(model.IsBillingBusy) || !model.IsBillingBusy) return;
            // Backend changes before its queued UI session notification is delivered.
            accountId = 99;
            generation = 42;
        };
        var plan = new BillingPlanOption(new("personal_monthly", "Personal", null, "month", "USD", 799, null),
            "personal_monthly", "Personal", "month", "$7.99", "", "Upgrade", true, false, 0, true);
        await (action switch
        {
            "checkout" => model.StartBillingCheckoutCommand.ExecuteAsync(plan),
            "portal" => ((IAsyncRelayCommand)model.ManageBillingCommand).ExecuteAsync(null),
            _ => ((IAsyncRelayCommand)model.RefreshBillingStatusCommand).ExecuteAsync(null)
        });
        Assert.NotEmpty(owners);
        Assert.All(owners, owner => Assert.Equal(new ClientBillingAccountContext(7, 41), owner));
        if (rejectedOwner) Assert.Equal("Current account feedback", model.BillingActionMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UseCloudDiscardsPreviousAccountBillingCompletion(bool fails)
    {
        var response = new TaskCompletionSource<ClientBillingSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hold = false;
        var billing = Proxy<IClientBillingService>((method, _) =>
            method.Name is nameof(IClientBillingService.RefreshCloudAsync) or nameof(IClientBillingService.RefreshAsync)
                ? hold ? response.Task : Task.FromResult(ActiveCloudSnapshot()) : DefaultValue(method.ReturnType));
        var mode = new FakeWorkspaceDataModeService();
        var model = CreateViewModel(new FakeSettingsService(), mode, billing, Reconciliation());
        await SignInAsync(model);
        hold = true;
        var pending = model.UseCloudWorkspaceCommand.ExecuteAsync(null);
        Assert.False(pending.IsCompleted);
        ApplyCurrentUser(model, 99);
        var message = model.CloudActionMessage;
        if (fails) response.SetException(new InvalidOperationException("Old billing failure"));
        else response.SetResult(ActiveCloudSnapshot());
        await pending;
        Assert.Equal(message, model.CloudActionMessage);
        Assert.True(model.IsBillingBusy);
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MigrationFailureAfterAccountChangeDoesNotLeakFeedback(bool responseFails)
    {
        var response = new TaskCompletionSource<LocalCloudMigrationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var migration = Proxy<ILocalToCloudMigrationService>((method, _) => method.Name switch
        {
            nameof(ILocalToCloudMigrationService.AnalyzeAsync) => Task.FromResult(new LocalCloudMigrationAnalysis()),
            nameof(ILocalToCloudMigrationService.UploadAsync) => response.Task,
            _ => DefaultValue(method.ReturnType)
        });
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), Billing(ActiveCloudSnapshot()),
            Reconciliation(), migration, Discovery(WorkspaceCatalogLoadResult.Available([])));
        await SignInAsync(model);
        var pending = ((IAsyncRelayCommand)model.SetUpCloudWorkspaceCommand).ExecuteAsync(null);
        Assert.False(pending.IsCompleted);
        ApplyCurrentUser(model, 99);
        var message = model.CloudActionMessage;
        if (responseFails) response.SetException(new InvalidOperationException("Previous account upload failed"));
        else response.SetResult(new LocalCloudMigrationResult { Success = true }); // Handoff detects the changed owner.
        await pending;
        Assert.Equal(message, model.CloudActionMessage);
        Assert.False(model.IsCloudWorkspaceTransitionRunning);
    }

    [Fact]
    public async Task SignedOutPreviewHasCompleteBenefitsButNoAuthorityOrAdditionalCalls()
    {
        var calls = 0;
        var backend = Proxy<IBackendSessionService>((method, _) =>
        {
            if (typeof(Task).IsAssignableFrom(method.ReturnType)) calls++;
            return DefaultValue(method.ReturnType);
        });
        var billing = Proxy<IClientBillingService>((method, _) =>
        {
            if (typeof(Task).IsAssignableFrom(method.ReturnType)) calls++;
            return method.Name is nameof(IClientBillingService.RefreshAsync) or nameof(IClientBillingService.RefreshCloudAsync)
                ? Task.FromResult(ClientBillingSnapshot.LocalOpen()) : DefaultValue(method.ReturnType);
        });
        var settings = new FakeSettingsService();
        var model = CreateViewModel(settings, new FakeWorkspaceDataModeService(), billing, Reconciliation(), backend: backend);
        Assert.False(model.ShowSignedOutPlanPreview);
        await model.InitializeAsync();
        var baseline = calls;
        Assert.True(model.ShowSignedOutPlanPreview);
        Assert.True(model.ShowPlanComparison);
        Assert.Equal("Free Cloud is included after sign-in. Upgrading is optional. Signing in does not upload your local data. After signing in, you can explicitly choose to move it to cloud.", model.SignedOutPlanExplanation);
        Assert.Empty(model.CloudPlanComparisonPlans);
        Assert.Empty(model.SubscriptionPlans);
        Assert.False(model.ShowActiveBillingCard);
        Assert.False(model.ShowBillingManagement);
        Assert.False(model.ShowCreditPacks);
        Assert.False(model.ShowAccountDeletionCard);
        var cards = model.DisplayedPlanComparisonPlans;
        Assert.Equal(2, cards.Count);
        Assert.Equal("Included after sign-in", cards[0].PriceText);
        Assert.Equal("Sign in for current pricing", cards[1].PriceText);
        Assert.Equal(12, cards[0].BenefitLines.Count);
        Assert.Equal(12, cards[1].BenefitLines.Count);
        Assert.Contains("3 boards", cards[0].BenefitLines);
        Assert.Contains("75 tasks total across your account", cards[0].BenefitLines);
        Assert.Contains("Completed tasks count until archived", cards[0].BenefitLines);
        Assert.Contains("25 GB account attachment storage", cards[1].BenefitLines);
        Assert.Contains("250 AI credits per billing period", cards[1].BenefitLines);
        Assert.Equal(6, cards[0].Benefits.Count(item => !item.IsIncluded));
        Assert.All(cards[1].Benefits, item => Assert.True(item.IsIncluded));
        foreach (var card in cards)
        {
            Assert.False(card.ShowCurrentBadge);
            Assert.False(card.IsUpgradePlan);
            Assert.False(card.ShowCheckoutButton);
            Assert.False(card.CheckoutAvailable);
            Assert.Null(card.CheckoutPlan);
            Assert.DoesNotContain("$", card.PriceText);
            Assert.False(model.StartBillingCheckoutCommand.CanExecute(card.CheckoutPlan));
            await model.StartBillingCheckoutCommand.ExecuteAsync(card.CheckoutPlan);
        }
        await model.EnsureInitializedAsync();
        Assert.Equal(baseline, calls);
        Assert.Null(settings.Get<object?>("CloudWorkspace.LastBillingSnapshot", null));
    }

    [Theory]
    [InlineData(SettingsBillingPresentationMode.Local, true)]
    [InlineData(SettingsBillingPresentationMode.Unavailable, true)]
    [InlineData(SettingsBillingPresentationMode.EnvironmentAccessDenied, false)]
    [InlineData(SettingsBillingPresentationMode.CloudOpen, false)]
    public void SignedOutPreviewKeepsLoadingRestrictedAndOpenModeStates(SettingsBillingPresentationMode mode, bool visible)
    {
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), Billing(ClientBillingSnapshot.LocalOpen()), Reconciliation());
        typeof(AccountPlanViewModel).GetProperty(nameof(model.BillingPresentationMode))!.SetValue(model, mode);
        Assert.False(model.ShowSignedOutPlanPreview);
        typeof(AccountPlanViewModel).GetProperty(nameof(model.IsCloudAccountResolving))!.SetValue(model, false);
        Assert.Equal(visible, model.ShowSignedOutPlanPreview);
        ApplyCurrentUser(model, 8);
        Assert.False(model.ShowSignedOutPlanPreview);
    }

    [Fact]
    public async Task AuthoritativePlanReplacesPreviewAndKnownOpenBackendNeverAdvertisesUpgradeAfterSignOut()
    {
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), Billing(ActiveCloudSnapshot()), Reconciliation());
        await SignInAsync(model);
        Assert.False(model.ShowSignedOutPlanPreview);
        Assert.Same(model.CloudPlanComparisonPlans, model.DisplayedPlanComparisonPlans);
        await ((IAsyncRelayCommand)model.SignOutCloudAccountCommand).ExecuteAsync(null);
        Assert.True(model.ShowSignedOutPlanPreview);
        Assert.Empty(model.CloudPlanComparisonPlans);
        Assert.All(model.DisplayedPlanComparisonPlans, card => Assert.False(card.ShowCurrentBadge));
        var open = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), Billing(ActiveCloudSnapshot() with { State = ClientBillingState.CloudOpen }), Reconciliation());
        await SignInAsync(open);
        Assert.False(open.ShowCommerce);
        Assert.False(open.ShowPlanComparison);
        Assert.False(open.ShowPlanPlaceholder);
        Assert.False(open.ShowUsagePlaceholder);
        await ((IAsyncRelayCommand)open.SignOutCloudAccountCommand).ExecuteAsync(null);
        Assert.False(open.ShowCommerce);
        Assert.False(open.ShowSignedOutPlanPreview);
        Assert.Equal("Billing disabled", open.PlanPlaceholderTitle);
        Assert.Contains("Billing is disabled", open.PlanPlaceholderDescription);
        Assert.Contains("Billing is disabled", open.UsagePlaceholderDescription);
        Assert.False(open.ShowPlaceholderSignInAction);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OffboardingFailureOrLateAccountChangeStopsDeletion(bool fails)
    {
        var response = new TaskCompletionSource<LocalCloudMigrationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var offboarding = Proxy<ICloudToLocalOffboardingService>((method, _) => method.Name == "GetLocalRecovery" ? null : response.Task);
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), Billing(ActiveCloudSnapshot()), Reconciliation(), offboarding: offboarding);
        await SignInAsync(model);
        var account = model.CaptureCloudAccountOperation();
        var pending = model.SaveCloudWorkspacesLocallyForAccountDeletionAsync(account);
        Assert.True(model.IsBillingBusy);
        ApplyCurrentUser(model, 8);
        var message = model.CloudActionMessage;
        if (fails) response.SetException(new InvalidOperationException("Old account error"));
        else response.SetResult(new LocalCloudMigrationResult { Success = true, Message = "Old account completed" });
        Assert.False(await pending);
        Assert.Equal(message, model.CloudActionMessage);
        Assert.False(model.IsBillingBusy);
        Assert.Null(await model.DeleteCloudAccountAsync("DELETE", true, account));
        Assert.Equal(8, model.CurrentUser?.Id);
    }

    [Fact]
    public async Task ExternalReturnReusesBillingRefreshAndNormalReopeningDoesNotRefreshAgain()
    {
        var forceFlags = new List<bool>();
        var lifecycleCalls = 0;
        var billing = Proxy<IClientBillingService>((method, args) =>
        {
            if (method.Name == nameof(IClientBillingService.SyncLifecycleAsync)) lifecycleCalls++;
            if (method.Name is nameof(IClientBillingService.RefreshCloudAsync) or nameof(IClientBillingService.RefreshAsync))
            {
                forceFlags.Add((bool)args![0]!);
                return Task.FromResult(ActiveCloudSnapshot());
            }
            return DefaultValue(method.ReturnType);
        });
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), billing, Reconciliation());
        await model.InitializeAsync(forceBillingRefresh: false);
        Assert.Equal([false], forceFlags);
        Assert.Equal(0, lifecycleCalls);
        Assert.Contains("Personal", model.BillingPlan);
        await model.EnsureInitializedAsync();
        Assert.Single(forceFlags);
        await model.InitializeAsync(forceBillingRefresh: false);
        Assert.Equal([false, false], forceFlags);
        Assert.Equal(0, lifecycleCalls);
        await ((IAsyncRelayCommand)model.RefreshBillingStatusCommand).ExecuteAsync(null);
        Assert.Equal([false, false, true], forceFlags);
        Assert.Equal(1, lifecycleCalls);
    }

    [Theory]
    [InlineData("apple", "app_store", false, "Access through")]
    [InlineData("apple", "app_store", true, "Access ends")]
    [InlineData("App_Store", null, false, "Access through")]
    [InlineData("appstore", "portal", false, "Access through")]
    [InlineData("ios", null, false, "Access through")]
    [InlineData(null, "APP_STORE", false, "Access through")]
    [InlineData("stripe", "portal", false, "Renews")]
    [InlineData("stripe", "portal", true, "Cancels on")]
    [InlineData("google_play", "play_store", false, "Renews")]
    [InlineData("google_play", "play_store", true, "Cancels on")]
    public async Task BillingPeriodDescribesOnlyConfirmedProviderStatus(
        string? provider, string? mode, bool canceled, string expected)
    {
        var end = DateTimeOffset.UtcNow.AddDays(7);
        var status = new BillingStatusDto("kanban_tasker", "7", "personal_monthly", "active", end, canceled, provider, mode);
        var snapshot = ActiveCloudSnapshot() with { Status = status };
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), Billing(snapshot), Reconciliation());

        await SignInAsync(model);

        Assert.Equal($"{expected} {end.LocalDateTime:MMM d, yyyy}", model.BillingRenewal);
        Assert.False(model.ShowSubscriptionPlans);
        Assert.Equal(mode is "portal" or "play_store", model.ShowBillingManagement);
    }

    [Theory]
    [InlineData("trialing", true, "Access through")]
    [InlineData("past_due", true, "Billing period ends")]
    [InlineData("unpaid", false, "Billing period ends")]
    [InlineData("active", false, "Billing period ends")]
    public async Task ApplePeriodAloneDoesNotPromiseAccess(string status, bool access, string expected)
    {
        var end = DateTimeOffset.UtcNow.AddDays(7);
        var snapshot = ActiveCloudSnapshot() with
        {
            Status = new BillingStatusDto("kanban_tasker", "7", "personal_monthly", status, end, false, "apple", "app_store"),
            HasWorkspaceAccess = access,
            State = access ? ClientBillingState.Active : ClientBillingState.Required
        };
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), Billing(snapshot), Reconciliation());

        await SignInAsync(model);

        Assert.Equal($"{expected} {end.LocalDateTime:MMM d, yyyy}", model.BillingRenewal);
    }

    [Fact]
    public async Task ApplePaymentDateDoesNotImplyPaidFeaturesOnFreeCloud()
    {
        var end = DateTimeOffset.UtcNow.AddDays(7);
        var active = ActiveCloudSnapshot();
        var snapshot = active with
        {
            Status = new BillingStatusDto("kanban_tasker", "7", "personal_monthly", "active", end, false, "apple", "app_store"),
            Entitlements = active.Entitlements! with { PlanCode = "free" }
        };
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), Billing(snapshot), Reconciliation());

        await SignInAsync(model);

        Assert.Equal($"Billing period ends {end.LocalDateTime:MMM d, yyyy}", model.BillingRenewal);
    }

    [Theory]
    [InlineData("Managed by Apple App Store", "Billing period ends")]
    [InlineData("Managed on web", "Renews")]
    [InlineData("Managed by Google Play", "Renews")]
    public async Task CachedPlanDoesNotRestoreAnOldAppleRenewalClaim(string management, string expected)
    {
        var settings = new FakeSettingsService();
        var first = CreateViewModel(settings, new FakeWorkspaceDataModeService(), Billing(ActiveCloudSnapshot()), Reconciliation());
        await SignInAsync(first);
        var cached = settings.Get<object?>("CloudWorkspace.LastBillingSnapshot", null)!;
        cached.GetType().GetProperty("Management")!.SetValue(cached, management);
        cached.GetType().GetProperty("Renewal")!.SetValue(cached, "Renews Jan 4, 2027");

        var reopened = CreateViewModel(settings, new FakeWorkspaceDataModeService(), Billing(ActiveCloudSnapshot()), Reconciliation());
        ApplyCurrentUser(reopened);
        var applied = (bool)typeof(AccountPlanViewModel)
            .GetMethod("TryApplyLastKnownCloudBillingSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(reopened, [null])!;

        Assert.True(applied);
        Assert.Equal($"{expected} Jan 4, 2027", reopened.BillingRenewal);
        Assert.False(reopened.ShowBillingManagement);
        Assert.False(reopened.CanPurchaseAiCreditPacks);
    }

    [Theory]
    [InlineData(null, false, null, true, false, "http://localhost:5002")]
    [InlineData("http://localhost:5002", false, "http://localhost:5002", true, false, "http://localhost:5002")]
    [InlineData(null, true, "https://localhost:7002", false, true, "https://localhost:7002")]
    [InlineData(" http://LOCALHOST:5002/ ", true, null, true, true, "https://localhost:7002")]
    [InlineData("https://api.example.invalid/", false, "https://API.example.invalid", true, true, "https://api.example.invalid")]
    [InlineData("https://api.example.invalid/A", false, "https://api.example.invalid/a", false, false, "https://api.example.invalid/A")]
    public async Task CachedBillingUsesResolvedBackendEndpoint(
        string? firstUrl, bool firstHttps, string? reopenedUrl, bool reopenedHttps, bool expected, string expectedOrigin)
    {
        var settings = new FakeSettingsService();
        var first = CreateViewModel(settings, new FakeWorkspaceDataModeService(), Billing(ActiveCloudSnapshot()), Reconciliation(),
            configuredBackendUrl: firstUrl, useHttpsForLocalApi: firstHttps);
        await SignInAsync(first);
        var cached = settings.Get<object?>("CloudWorkspace.LastBillingSnapshot", null)!;
        Assert.Equal(expectedOrigin, cached.GetType().GetProperty("BackendOrigin")!.GetValue(cached));
        var reopened = CreateViewModel(settings, new FakeWorkspaceDataModeService(), Billing(ActiveCloudSnapshot()), Reconciliation(),
            configuredBackendUrl: reopenedUrl, useHttpsForLocalApi: reopenedHttps);
        ApplyCurrentUser(reopened);
        var applied = (bool)typeof(AccountPlanViewModel)
            .GetMethod("TryApplyLastKnownCloudBillingSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(reopened, [null])!;
        Assert.Equal(expected, applied);
        Assert.False(reopened.ShowBillingManagement);
        Assert.False(reopened.ShowSubscriptionPlans);
        Assert.False(reopened.CanPurchaseAiCreditPacks);
        if (!expected) Assert.DoesNotContain("Personal", reopened.BillingPlan);
    }

    [Theory]
    [InlineData(7, false, false, true)]
    [InlineData(8, false, false, false)]
    [InlineData(7, true, false, false)]
    [InlineData(7, false, true, false)]
    public async Task CachedBillingRequiresSameAccountAndEnvironmentIncludingAfterRestart(
        int userId, bool legacy, bool foreignEnvironment, bool expected)
    {
        var settings = new FakeSettingsService();
        var first = CreateViewModel(settings, new FakeWorkspaceDataModeService(), Billing(ActiveCloudSnapshot()), Reconciliation());
        await SignInAsync(first);
        var cached = settings.Get<object?>("CloudWorkspace.LastBillingSnapshot", null)!;
        if (legacy) cached.GetType().GetProperty("AccountId")!.SetValue(cached, null);
        if (foreignEnvironment) cached.GetType().GetProperty("BackendOrigin")!.SetValue(cached, "https://other.example.invalid");
        // Even a snapshot that formerly offered provider management is display-only.
        cached.GetType().GetProperty("ShowBillingManagement")!.SetValue(cached, true);
        var reopened = CreateViewModel(settings, new FakeWorkspaceDataModeService(), Billing(ActiveCloudSnapshot()), Reconciliation());
        ApplyCurrentUser(reopened, userId);
        var applied = (bool)typeof(AccountPlanViewModel)
            .GetMethod("TryApplyLastKnownCloudBillingSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(reopened, [null])!;
        Assert.Equal(expected, applied);
        Assert.False(reopened.ShowBillingManagement);
        Assert.False(reopened.ShowSubscriptionPlans);
        Assert.False(reopened.CanPurchaseAiCreditPacks);
        if (!expected) Assert.DoesNotContain("Personal", reopened.BillingPlan);
    }

    [Fact]
    public async Task AccountSwitchClearsDetailedBillingAndSignOutClearsIdentity()
    {
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), Billing(ActiveCloudSnapshot()), Reconciliation());
        await SignInAsync(model);
        Assert.Contains("Personal", model.BillingPlan);
        ApplyCurrentUser(model, 8);
        Assert.DoesNotContain("Personal", model.BillingPlan);
        Assert.Empty(model.SubscriptionPlans);
        Assert.Empty(model.CreditPacks);
        Assert.Empty(model.CloudPlanComparisonPlans);
        Assert.False(model.CanPurchaseAiCreditPacks);
        Assert.False(model.ShowBillingManagement);
        Assert.Equal("0", model.BillingBoardLimit);
        Assert.Equal("0", model.BillingTaskLimit);
        await ((IAsyncRelayCommand)model.SignOutCloudAccountCommand).ExecuteAsync(null);
        Assert.Null(model.AccountEmail);
        Assert.Empty(model.LinkedIdentityItems);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateBillingResultOrErrorCannotOverwriteAnotherAccount(bool fails)
    {
        var response = new TaskCompletionSource<ClientBillingSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var billing = Proxy<IClientBillingService>((method, _) => method.Name == nameof(IClientBillingService.RefreshCloudAsync)
            ? response.Task : DefaultValue(method.ReturnType));
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), billing, Reconciliation());
        ApplyCurrentUser(model);
        typeof(AccountPlanViewModel).GetProperty(nameof(AccountPlanViewModel.IsCloudAccountResolving))!.SetValue(model, false);
        var refresh = ((IAsyncRelayCommand)model.RefreshBillingStatusCommand).ExecuteAsync(null);
        ApplyCurrentUser(model, 8);
        if (fails) response.SetException(new InvalidOperationException("Old account failure"));
        else response.SetResult(ActiveCloudSnapshot());
        await refresh;
        Assert.DoesNotContain("Personal", model.BillingPlan);
        Assert.DoesNotContain("Old account", model.BillingActionMessage);
        Assert.Contains("unavailable", model.PlanSummary);
    }

    [Fact]
    public async Task SuccessfulDiscoveryClearsOnlyItsPreviousFailureMessage()
    {
        var catalog = WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.Unavailable, "Cloud discovery failed.");
        var discovery = Proxy<ICloudWorkspaceDiscoveryService>((method, _) => Task.FromResult(catalog));
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), Billing(ActiveCloudSnapshot()), Reconciliation(), discovery: discovery);
        await SignInAsync(model);
        Assert.Equal("Cloud discovery failed.", model.CloudActionMessage);
        catalog = WorkspaceCatalogLoadResult.Available([]);
        await ((IAsyncRelayCommand)model.RefreshBillingStatusCommand).ExecuteAsync(null);
        Assert.Empty(model.CloudActionMessage);
        typeof(AccountPlanViewModel).GetProperty(nameof(AccountPlanViewModel.CloudActionMessage))!.SetValue(model, "Preserved migration warning.");
        await ((IAsyncRelayCommand)model.RefreshBillingStatusCommand).ExecuteAsync(null);
        Assert.Equal("Preserved migration warning.", model.CloudActionMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeletionPreviewDoesNotLeavePreparingMessageAfterCompletion(bool fails)
    {
        var backend = Proxy<IBackendSessionService>((method, _) => method.Name == nameof(IBackendSessionService.GetAccountDeletionSummaryAsync)
            ? fails ? Task.FromException<AccountDeletionSummaryDto?>(new InvalidOperationException("Synthetic failure"))
                : Task.FromResult<AccountDeletionSummaryDto?>(null)
            : DefaultValue(method.ReturnType));
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), Billing(ActiveCloudSnapshot()), Reconciliation(), backend: backend);
        await model.LoadAccountDeletionSummaryAsync();
        Assert.False(model.IsBillingBusy);
        Assert.DoesNotContain("Preparing", model.BillingActionMessage);
        if (fails) Assert.NotEmpty(model.BillingActionMessage);
        else Assert.Empty(model.BillingActionMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateInitializationCannotRestoreSignedOutAccount(bool fails)
    {
        var response = new TaskCompletionSource<AuthUserDto?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = Proxy<IBackendSessionService>((method, _) => method.Name == nameof(IBackendSessionService.GetCurrentUserAsync)
            ? response.Task : DefaultValue(method.ReturnType));
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), Billing(ActiveCloudSnapshot()), Reconciliation(), backend: backend);
        ApplyCurrentUser(model);
        var initialization = model.InitializeAsync();
        await ((IAsyncRelayCommand)model.SignOutCloudAccountCommand).ExecuteAsync(null);
        if (fails) response.SetException(new InvalidOperationException("Synthetic old-session failure"));
        else response.SetResult(new AuthUserDto { Id = 7, Email = "old@example.invalid" });
        await initialization;
        Assert.False(model.HasSignedInAccount);
        Assert.Null(model.AccountEmail);
        Assert.DoesNotContain("old@example.invalid", model.CurrentAccountText);
        Assert.Empty(model.LinkedIdentityItems);
    }

    [Fact]
    public async Task SummaryNeverPresentsCachedOrForeignPlanAsVerified()
    {
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), Billing(ActiveCloudSnapshot()), Reconciliation());
        Assert.Equal("Sign in to check your cloud plan.", model.PlanSummary);
        await SignInAsync(model);
        Assert.StartsWith("Plan: ", model.PlanSummary);
        typeof(AccountPlanViewModel).GetMethod("TryApplyLastKnownCloudBillingSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(model, [null]);
        Assert.StartsWith("Last known plan: ", model.PlanSummary);
        ApplyCurrentUser(model, 999);
        Assert.Contains("unavailable", model.PlanSummary);
        typeof(AccountPlanViewModel).GetMethod("ApplyCurrentUser", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(model, [null]);
        Assert.Equal("Sign in to check your cloud plan.", model.PlanSummary);
    }

    [Fact]
    public async Task AccountPageAndSettingsSummaryShareOnePendingInitialization()
    {
        var release = new TaskCompletionSource<ClientBillingSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshCount = 0;
        var billing = Proxy<IClientBillingService>((method, _) =>
        {
            if (method.Name is nameof(IClientBillingService.RefreshAsync) or nameof(IClientBillingService.RefreshCloudAsync))
            {
                Interlocked.Increment(ref refreshCount);
                return release.Task;
            }
            return DefaultValue(method.ReturnType);
        });
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), billing, Reconciliation());
        var first = model.InitializeAsync();
        var summary = model.EnsureInitializedAsync();
        var reopened = model.InitializeAsync();
        Assert.Same(first, summary);
        Assert.Same(first, reopened);
        Assert.Equal(1, refreshCount);
        release.SetResult(ClientBillingSnapshot.LocalOpen());
        await Task.WhenAll(first, summary, reopened);
        await model.EnsureInitializedAsync();
        Assert.Equal(1, refreshCount);
    }

    [Fact]
    public void SettingsSummaryExposesNoMutationCommands()
    {
        var summary = typeof(IAccountPlanSummary);
        Assert.All(summary.GetProperties(), property => Assert.False(property.CanWrite));
        Assert.DoesNotContain(summary.GetProperties(), property => typeof(System.Windows.Input.ICommand).IsAssignableFrom(property.PropertyType));
    }

    [Fact]
    public void MigrationFeedbackIsClearedWhenAccountOwnerChanges()
    {
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), Billing(ActiveCloudSnapshot()), Reconciliation());
        ApplyCurrentUser(model, 7);
        typeof(AccountPlanViewModel).GetProperty(nameof(AccountPlanViewModel.CloudActionMessage))!.SetValue(model, "Account-specific recovery information.");
        ApplyCurrentUser(model, 8);
        Assert.Empty(model.CloudActionMessage);
        Assert.False(model.HasCloudActionMessage);
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExistingEmptyWorkspace_OffersMigrationOnlyWhenServerConfirmsReuse(bool reusable)
    {
        var billing = Proxy<IClientBillingService>((method, _) =>
            method.Name == nameof(IClientBillingService.RefreshCloudAsync)
                ? Task.FromResult(ActiveCloudSnapshot()) : DefaultValue(method.ReturnType));
        var reconciliation = Proxy<ICloudSessionReconciliationService>((method, _) =>
            method.Name == nameof(ICloudSessionReconciliationService.ReconcileAsync)
                ? Task.FromResult(WorkspaceCatalogState.Available) : DefaultValue(method.ReturnType));
        var mode = new FakeWorkspaceDataModeService();
        var viewModel = CreateViewModel(new FakeSettingsService(), mode, billing, reconciliation,
            SuccessfulMigration(), Discovery(WorkspaceCatalogLoadResult.Available([new WorkspaceDto { Id = 41 }])
                with { CanReuseEmptyWorkspacesForImport = reusable }));
        var prompts = new List<CloudWorkspacePrompt>();
        viewModel.CloudWorkspacePromptRequested += (_, prompt) => prompts.Add(prompt);
        await SignInAsync(viewModel);
        Assert.True(viewModel.ShowUseCloudWorkspace);
        Assert.Equal(reusable, viewModel.ShowSetUpCloudWorkspace);
        Assert.Equal(reusable ? CloudWorkspacePromptKind.MoveLocalWorkspace : CloudWorkspacePromptKind.UseExistingCloud,
            Assert.Single(prompts).Kind);
        var usePrompt = viewModel.GetCloudWorkspacePrompt(CloudWorkspacePromptKind.UseExistingCloud);
        Assert.NotNull(usePrompt);
        Assert.True(viewModel.IsCloudWorkspacePromptCurrent(usePrompt));
        var movePrompt = viewModel.GetCloudWorkspacePrompt(CloudWorkspacePromptKind.MoveLocalWorkspace);
        if (reusable)
        {
            Assert.NotNull(movePrompt);
            Assert.True(viewModel.IsCloudWorkspacePromptCurrent(movePrompt));
            Assert.NotEqual(usePrompt, movePrompt);
        }
        else Assert.Null(movePrompt);
        await InvokeSetUpCloudWorkspaceAsync(viewModel);
        Assert.Equal(reusable ? WorkspaceDataMode.Cloud : WorkspaceDataMode.Local, mode.CurrentMode);
    }

    [Fact]
    public async Task UseCloudWorkspace_WhenWorkspaceReconciliationFails_RestoresLocalMode()
    {
        var settings = new FakeSettingsService();
        settings.Set("CloudMigration.CompletedAt", "2026-08-23T00:00:00Z");
        var dataMode = new FakeWorkspaceDataModeService();
        var billing = Proxy<IClientBillingService>((method, _) =>
            method.Name == nameof(IClientBillingService.RefreshCloudAsync)
                ? Task.FromResult(ActiveCloudSnapshot())
                : DefaultValue(method.ReturnType));
        var reconciliation = Proxy<ICloudSessionReconciliationService>((method, _) =>
            method.Name == nameof(ICloudSessionReconciliationService.ReconcileAsync)
                ? Task.FromResult(WorkspaceCatalogState.Unavailable)
                : DefaultValue(method.ReturnType));
        var viewModel = CreateViewModel(settings, dataMode, billing, reconciliation);
        ApplyCurrentUser(viewModel);

        await viewModel.UseCloudWorkspaceCommand.ExecuteAsync(null);

        Assert.Equal(WorkspaceDataMode.Local, dataMode.CurrentMode);
        Assert.Contains("still using local data", viewModel.CloudActionMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UseCloudWorkspace_WhenWorkspaceReconciliationSucceeds_KeepsCloudMode()
    {
        var settings = new FakeSettingsService();
        settings.Set("CloudMigration.CompletedAt", "2026-08-23T00:00:00Z");
        var dataMode = new FakeWorkspaceDataModeService();
        var billing = Proxy<IClientBillingService>((method, _) =>
            method.Name == nameof(IClientBillingService.RefreshCloudAsync)
                ? Task.FromResult(ActiveCloudSnapshot())
                : DefaultValue(method.ReturnType));
        var reconciliation = Proxy<ICloudSessionReconciliationService>((method, _) =>
            method.Name == nameof(ICloudSessionReconciliationService.ReconcileAsync)
                ? Task.FromResult(WorkspaceCatalogState.Available)
                : DefaultValue(method.ReturnType));
        var viewModel = CreateViewModel(settings, dataMode, billing, reconciliation);
        ApplyCurrentUser(viewModel);

        await viewModel.UseCloudWorkspaceCommand.ExecuteAsync(null);

        Assert.Equal(WorkspaceDataMode.Cloud, dataMode.CurrentMode);
        Assert.Equal("Cloud workspace is active.", viewModel.CloudActionMessage);
    }

    [Fact]
    public async Task SetUpCloudWorkspace_WhenWorkspaceReconciliationFails_RestoresLocalMode()
    {
        var settings = new FakeSettingsService();
        var dataMode = new FakeWorkspaceDataModeService();
        var billing = Proxy<IClientBillingService>((method, _) =>
            method.Name == nameof(IClientBillingService.RefreshCloudAsync)
                ? Task.FromResult(ActiveCloudSnapshot())
                : DefaultValue(method.ReturnType));
        var reconciliation = Proxy<ICloudSessionReconciliationService>((method, _) =>
            method.Name == nameof(ICloudSessionReconciliationService.ReconcileAsync)
                ? Task.FromResult(WorkspaceCatalogState.Unavailable)
                : DefaultValue(method.ReturnType));
        var migration = SuccessfulMigration();
        var reads = 0;
        var viewModel = CreateViewModel(settings, dataMode, billing, reconciliation, migration,
            Proxy<ICloudWorkspaceDiscoveryService>((_, _) => Task.FromResult(WorkspaceCatalogLoadResult.Available(
                ++reads <= 2 ? [] : [new WorkspaceDto { Id = 41 }]))));
        await SignInAsync(viewModel);

        await InvokeSetUpCloudWorkspaceAsync(viewModel);

        Assert.Equal(WorkspaceDataMode.Local, dataMode.CurrentMode);
        Assert.Contains("Local mode remains active", viewModel.CloudActionMessage, StringComparison.OrdinalIgnoreCase);
        Assert.True(viewModel.ShowUseCloudWorkspace);
        Assert.False(viewModel.ShowSetUpCloudWorkspace);
    }

    [Fact]
    public async Task SetUpCloudWorkspace_WhenWorkspaceReconciliationSucceeds_KeepsCloudMode()
    {
        var settings = new FakeSettingsService();
        var dataMode = new FakeWorkspaceDataModeService();
        var billing = Proxy<IClientBillingService>((method, _) =>
            method.Name == nameof(IClientBillingService.RefreshCloudAsync)
                ? Task.FromResult(ActiveCloudSnapshot())
                : DefaultValue(method.ReturnType));
        var reconciliation = Proxy<ICloudSessionReconciliationService>((method, _) =>
            method.Name == nameof(ICloudSessionReconciliationService.ReconcileAsync)
                ? Task.FromResult(WorkspaceCatalogState.Available)
                : DefaultValue(method.ReturnType));
        var migration = SuccessfulMigration();
        var viewModel = CreateViewModel(settings, dataMode, billing, reconciliation, migration,
            Discovery(WorkspaceCatalogLoadResult.Available([])));
        ApplyCurrentUser(viewModel);

        await InvokeSetUpCloudWorkspaceAsync(viewModel);

        Assert.Equal(WorkspaceDataMode.Cloud, dataMode.CurrentMode);
    }

    [Theory]
    [InlineData("Microsoft")]
    [InlineData("Google")]
    [InlineData("Apple")]
    public void IndependentSignInShowsOnlyConfiguredProviderWithoutHostedCheckout(string provider)
    {
        var backend = Proxy<IBackendSessionService>((method, _) =>
            method.Name == "get_UsesServerSignIn" ? true : DefaultValue(method.ReturnType));
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(),
            Billing(ActiveCloudSnapshot()), Reconciliation(), backend: backend, independentProvider: provider);

        Assert.False(model.UsesOidc);
        Assert.False(model.UsesHostedSignIn);
        Assert.Equal(provider == "Microsoft", model.HasMicrosoftProvider);
        Assert.Equal(provider == "Apple", model.HasAppleProvider);
        Assert.Equal(provider == "Google", model.HasBrowserProvider);
        Assert.False(model.ShowCommerce);
        Assert.False(model.ShowSignedOutPlanPreview);
    }

    [Theory]
    [InlineData("Microsoft", "Apple")]
    [InlineData("Google", "Microsoft")]
    [InlineData("Apple", "Google")]
    public async Task IndependentUnlinkRequiresAnotherEnabledMethod(string enabled, string disabled)
    {
        var operations = new List<string>();
        var backend = Proxy<IBackendSessionService>((method, _) =>
        {
            if (method.Name.Contains("Unlink", StringComparison.Ordinal)) operations.Add(method.Name);
            return method.Name == "get_UsesServerSignIn" ? true : DefaultValue(method.ReturnType);
        });
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(),
            Billing(ActiveCloudSnapshot()), Reconciliation(), backend: backend, independentProvider: enabled);
        ApplyLinkedMethods(model, enabled, disabled);
        var available = model.LinkedIdentityItems[0];
        var unavailable = model.LinkedIdentityItems[1];

        Assert.False(available.ShowUnlink);
        Assert.Empty(model.GetUnlinkVerifiers(available));
        Assert.False(model.UnlinkIdentityCommand.CanExecute(available));
        Assert.True(unavailable.ShowUnlink);
        Assert.True(model.UnlinkIdentityCommand.CanExecute(unavailable));
        Assert.Same(available, Assert.Single(model.GetUnlinkVerifiers(unavailable)));

        // Even a stale dialog or direct invocation cannot launch a disabled provider.
        await model.UnlinkIdentityAsync(available, unavailable);
        Assert.Empty(operations);
        Assert.Equal(2, model.LinkedIdentityItems.Count);
        Assert.False(model.IsBillingBusy);

        ApplyLinkedMethods(model, enabled, enabled);
        Assert.Same(model.LinkedIdentityItems[1], Assert.Single(model.GetUnlinkVerifiers(model.LinkedIdentityItems[0])));
        Assert.True(model.UnlinkIdentityCommand.CanExecute(model.LinkedIdentityItems[0]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnlinkRespectsServerOnlyAndHostedProviderModes(bool serverOnly)
    {
        var backend = Proxy<IBackendSessionService>((method, _) =>
            method.Name == "get_UsesServerSignIn" ? serverOnly : DefaultValue(method.ReturnType));
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(),
            Billing(ActiveCloudSnapshot()), Reconciliation(), backend: backend);
        ApplyLinkedMethods(model, "microsoft", "apple", "google");
        Assert.Equal(!serverOnly, model.CanUnlinkIdentity);
        foreach (var item in model.LinkedIdentityItems)
        {
            Assert.Equal(!serverOnly, item.ShowUnlink);
            Assert.Equal(!serverOnly, model.UnlinkIdentityCommand.CanExecute(item));
            Assert.Equal(serverOnly ? 0 : 2, model.GetUnlinkVerifiers(item).Count());
        }
    }

    private static void ApplyLinkedMethods(AccountPlanViewModel model, params string[] providers) =>
        typeof(AccountPlanViewModel)
            .GetMethod("ApplyCurrentUser", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(model, [new AuthUserDto
            {
                Id = 7, CurrentIdentityId = 1,
                Identities = providers.Select((provider, index) =>
                    new UserIdentityDto { Id = index + 1, Provider = provider }).ToList()
            }]);

    [Fact]
    public void ServerSignInDoesNotAdvertiseHostedPlansBeforeAccessIsKnown()
    {
        var backend = Proxy<IBackendSessionService>((method, _) =>
            method.Name == "get_UsesServerSignIn" ? true : DefaultValue(method.ReturnType));
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(),
            Billing(ActiveCloudSnapshot()), Reconciliation(), backend: backend);

        Assert.False(model.ShowHostedSignIn);
        Assert.False(model.ShowSignedOutPlanPreview);
        Assert.False(model.ShowPlanComparison);
        Assert.False(model.ShowCommerce);
        Assert.Equal("Account", model.AccountTitle);
        Assert.Equal("Continue with single sign-on", model.BrowserSignInText);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task ServerLimitsAreIndependentOfHostedCheckout(bool serverSignIn, bool connected)
    {
        var backend = Proxy<IBackendSessionService>((method, _) =>
            method.Name == "get_UsesServerSignIn" ? serverSignIn : DefaultValue(method.ReturnType));
        var subscription = new BillingPlanOption(new("personal_monthly", "Personal", null, "month", "USD", 799, null),
            "personal_monthly", "Personal", "month", "$7.99", "Features", "Subscribe", true, false, 0, true);
        var pack = new BillingPlanOption(new("credits", "Credits", null, "once", "USD", 499, null),
            "credits", "Credits", "once", "$4.99", "", "Buy credits", false, true, 500, true);
        var snapshot = ActiveCloudSnapshot() with
        {
            State = connected ? ClientBillingState.Active : ClientBillingState.CloudOpen,
            Status = new("sample", "7", "free", connected ? "active" : "disabled", null, false, null, "portal"),
            Entitlements = new("sample", "7", "free", connected ? "active" : "disabled",
                new Dictionary<string, object?> { ["workspace_access"] = true }),
            MaxBoards = 9,
            StorageUsage = new(0, 0, 0, 0, false, 0),
            // Even a stale hosted catalog must not enable commerce on an independent server.
            SubscriptionPlans = [subscription],
            CreditPacks = [pack]
        };
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), Billing(snapshot),
            Reconciliation(), backend: backend);
        ApplyCurrentUser(model);
        typeof(AccountPlanViewModel).GetProperty(nameof(model.IsCloudAccountResolving))!.SetValue(model, false);
        typeof(AccountPlanViewModel).GetMethod("ApplyBillingSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(model, [snapshot, false]);

        Assert.Equal(connected, model.ShowCommerce);
        Assert.Equal(!serverSignIn && connected, model.ShowHostedPlanAction);
        Assert.Equal("9", model.BillingBoardLimit);
        Assert.Equal(!serverSignIn, model.ShowBillingManagement);
        Assert.Equal(!serverSignIn, model.ShowSubscriptionPlans);
        Assert.Equal(!serverSignIn, model.ShowPlanComparison);
        Assert.Equal(!serverSignIn, model.ShowCreditPacks);
        Assert.False(model.CanPurchaseAiCreditPacks);
        await model.RefreshRegionalAvailabilityAsync();
        Assert.True(model.IsCreditRegionAvailable);
        Assert.Equal(!serverSignIn, model.CanPurchaseAiCreditPacks);
        Assert.Equal(!serverSignIn, model.StartBillingCheckoutCommand.CanExecute(subscription));
        Assert.Equal(!serverSignIn, model.ManageBillingCommand.CanExecute(null));
        if (serverSignIn)
        {
            Assert.Empty(model.DisplayedPlanComparisonPlans);
            Assert.DoesNotContain("Personal", model.BillingStorageDetail);
            Assert.DoesNotContain("Free Cloud", model.BillingStorageSummary);
            Assert.DoesNotContain("Free Cloud", model.PlanSummary);
        }
    }

    private static BillingOverviewDto IndependentOverview() => new(
        [
            new("free", "Starter", null, "free", null, null, null),
            new("studio_monthly", "Studio", "Team boards", "month", "USD", 499, null, CheckoutAvailable: true),
            new("annual", "Annual", null, "year", "USD", 4900, null, CheckoutAvailable: true),
            new("draft", "Preview", null, "month", "USD", 799, null, CheckoutAvailable: false),
            new("not_priced", "Preview", null, "month", null, null, null),
            new("pack", "Credits", null, "one_time", "USD", 799, null)
        ],
        new("example_boards", "7", "free", "active", null, false, null, "checkout", AccessSource: "free"),
        new("example_boards", "7", "free", "active", new Dictionary<string, object?> { ["workspace_access"] = true }),
        null, BillingEnabled: true);

    [Theory]
    [InlineData("DesktopBridge")]
    [InlineData("Web")]
    public void IndependentCheckoutRequiresAConfiguredReturnAndMatchingCurrentAccount(string mode)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var overview = IndependentOverview();
        bool Matches(BillingOverviewDto value) => IndependentBillingCatalog.IsConfigured(config, value, 7);
        Assert.False(Matches(overview));
        config["Billing:ProductCode"] = "example_boards";
        Assert.False(Matches(overview));
        config["Billing:CheckoutReturnMode"] = "WinUiProtocol";
        Assert.False(Matches(overview));
        config["Billing:CheckoutReturnMode"] = mode;
        Assert.True(Matches(overview));
        config["Billing:CheckoutProvider"] = "paypal";
        Assert.False(Matches(overview));
        config["Billing:CheckoutProvider"] = "stripe";
        Assert.True(Matches(overview));
        Assert.False(Matches(overview with { BillingEnabled = false }));
        Assert.False(Matches(overview with { BillingEnabled = null }));
        Assert.False(Matches(overview with { Status = overview.Status with { SubscriptionStatus = "disabled" } }));
        Assert.False(Matches(overview with { Status = overview.Status with { ProductCode = "other" } }));
        Assert.False(Matches(overview with { Entitlements = overview.Entitlements with { ProductCode = "other" } }));
        Assert.False(Matches(overview with { Entitlements = overview.Entitlements with { AccountId = "8" } }));
        Assert.False(IndependentBillingCatalog.IsConfigured(config, overview, 8));
        config["Billing:ProductCode"] = "EXAMPLE_BOARDS";
        Assert.False(Matches(overview));
    }

    [Theory]
    [InlineData("portal")]
    [InlineData("app_store")]
    [InlineData("play_store")]
    [InlineData("complimentary")]
    [InlineData("disabled")]
    public void IndependentCatalogDoesNotOfferAnotherSubscription(string management)
    {
        var overview = IndependentOverview();
        var plans = IndependentBillingCatalog.Plans(overview with
        {
            Status = overview.Status with { PlanCode = "studio_monthly", ManagementMode = management }
        });
        Assert.All(plans, plan => Assert.False(plan.CheckoutAvailable));
    }

    [Fact]
    public void RevalidatingCheckoutRejectsPriceOrAvailabilityChangesButAcceptsFreshDtoInstances()
    {
        var overview = IndependentOverview();
        var status = overview.Status with { AccessSource = "free", PlanCode = null, SubscriptionStatus = "none" };
        var offers = IndependentBillingCatalog.Plans(overview with { Status = status });
        var selected = offers.First(p => p.CheckoutAvailable);
        var copy = selected with { Plan = selected.Plan with { Features = new Dictionary<string, object?>() } };
        Assert.True(IndependentBillingCatalog.IsCurrentOffer(offers, copy));
        Assert.False(IndependentBillingCatalog.IsCurrentOffer([], copy));
        Assert.False(IndependentBillingCatalog.IsCurrentOffer([copy with { CheckoutAvailable = false }], selected));
        Assert.False(IndependentBillingCatalog.IsCurrentOffer([copy with { Plan = copy.Plan with { UnitAmount = 123456 } }], selected));
        Assert.False(IndependentBillingCatalog.IsCurrentOffer([copy with { BillingInterval = "week" }], selected));
    }

    [Fact]
    public void ConflictingPaidOrUnverifiedDataCannotOpenCheckout()
    {
        var overview = IndependentOverview();
        var free = overview.Status with { AccessSource = "free", PlanCode = null, SubscriptionStatus = "none" };
        var active = overview with { Status = free };
        Assert.Equal(2, IndependentBillingCatalog.Plans(active).Count(p => p.CheckoutAvailable));
        var omitted = System.Text.Json.JsonSerializer.Deserialize<BillingPlanDto>(
            """{"planCode":"studio","billingInterval":"month","currency":"usd","unitAmount":400}""",
            System.Text.Json.JsonSerializerOptions.Web)!;
        Assert.Null(IndependentBillingCatalog.CurrentName(active with { Plans = [active.Plans[0], active.Plans[0]] }));
        foreach (var conflict in new[]
        {
            active with { Plans = [omitted] },
            active with { Status = free with { SubscriptionStatus = "active" } },
            active with { Status = free with { SubscriptionStatus = "trialing" } },
            active with { Status = free with { SubscriptionStatus = "unpaid" } },
            active with { Status = free with { SubscriptionStatus = "past_due" } },
            active with { Status = free with { SubscriptionStatus = "paused" } },
            active with { Status = free with { CancelAtPeriodEnd = true } },
            active with { Status = free with { Provider = "apple" } },
            active with { Status = free with { AccessSource = "complimentary" } },
            active with { Entitlements = active.Entitlements with { PlanCode = "studio_monthly" } },
            active with { Plans = [active.Plans[1], active.Plans[1]] },
            active with { Plans = [active.Plans[1] with { Currency = "eur" }] }
        })
            Assert.DoesNotContain(IndependentBillingCatalog.Plans(conflict), plan => plan.CheckoutAvailable);
    }

    [Fact]
    public void ServerCatalogRendersItsActualRecurringPlansAndDropsCommandsAfterLosingAccess()
    {
        var overview = IndependentOverview();
        var backend = Proxy<IBackendSessionService>((method, _) =>
            method.Name == "get_UsesServerSignIn" ? true : DefaultValue(method.ReturnType));
        var snapshot = ActiveCloudSnapshot() with
        {
            Status = overview.Status, Entitlements = overview.Entitlements,
            SubscriptionPlans = IndependentBillingCatalog.Plans(overview), CreditPacks = [],
            IndependentCheckoutConfigured = true, IndependentPlanName = IndependentBillingCatalog.CurrentName(overview)
        };
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), Billing(snapshot),
            Reconciliation(), backend: backend);
        ApplyCurrentUser(model);
        typeof(AccountPlanViewModel).GetProperty(nameof(model.IsCloudAccountResolving))!.SetValue(model, false);
        void Apply(ClientBillingSnapshot value) =>
            typeof(AccountPlanViewModel).GetMethod("ApplyBillingSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(model, [value, false]);
        Apply(snapshot);
        Assert.True(model.ShowServerPlans);
        Assert.Equal("Starter", model.BillingPlanDisplayName);
        Assert.Equal(5, model.ServerPlans.Count);
        Assert.Equal("Starter", Assert.Single(model.ServerPlans, p => p.IsCurrentPlan).DisplayName);
        var studio = Assert.Single(model.ServerPlans, p => p.PlanCode == "studio_monthly");
        Assert.Equal("USD 4.99 / month", studio.PriceText);
        Assert.Equal("USD 49.00 / year", Assert.Single(model.ServerPlans, p => p.PlanCode == "annual").PriceText);
        Assert.Equal(2, model.ServerPlans.Count(p => p.CheckoutAvailable));
        Assert.True(model.StartBillingCheckoutCommand.CanExecute(studio.CheckoutPlan));
        Assert.False(model.ShowCreditPacks);
        Assert.DoesNotContain("Personal", model.PlanComparisonDescription);
        Apply(snapshot with { State = ClientBillingState.Unavailable });
        Assert.False(model.ShowServerPlans);
        Assert.False(model.StartBillingCheckoutCommand.CanExecute(studio.CheckoutPlan));
    }

    private static AccountPlanViewModel CreateViewModel(
        ISettingsService settings,
        IWorkspaceDataModeService dataMode,
        IClientBillingService billing,
        ICloudSessionReconciliationService reconciliation,
        ILocalToCloudMigrationService? migration = null,
        ICloudWorkspaceDiscoveryService? discovery = null,
        IBackendSessionService? backend = null,
        ICloudToLocalOffboardingService? offboarding = null,
        string? configuredBackendUrl = null,
        bool useHttpsForLocalApi = false,
        IBillingCheckoutPresentation? billingReturns = null,
        string? independentProvider = null) =>
        new(
            settings,
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["CloudWorkspace:Enabled"] = "true",
                    ["Authentication:Mode"] = independentProvider is null ? "Oidc" : "Providers",
                    ["Authentication:Microsoft:Enabled"] = (independentProvider == "Microsoft").ToString(),
                    ["Authentication:Google:Enabled"] = (independentProvider == "Google").ToString(),
                    ["Authentication:AppleSignIn:Enabled"] = (independentProvider == "Apple").ToString(),
                    ["Graph:ClientId"] = "synthetic-client-id",
                    ["Backend:Scopes:0"] = "api://test/access_as_user",
                    ["Backend:BaseUrl"] = configuredBackendUrl,
                    ["Backend:UseHttpsForLocalApi"] = useHttpsForLocalApi.ToString()
                })
                .Build(),
            Proxy<IGraphAuthService>((method, _) => method.Name == nameof(IGraphAuthService.SignInInteractiveAsync)
                ? Task.FromResult("synthetic-provider-token") : DefaultValue(method.ReturnType)),
            billing,
            billingReturns ?? Stub<IBillingCheckoutPresentation>(),
            Stub<IExternalAuthReturnCoordinator>(),
            backend ?? SignedInBackend(),
            reconciliation,
            dataMode,
            migration ?? Stub<ILocalToCloudMigrationService>(),
            offboarding ?? Stub<ICloudToLocalOffboardingService>(),
            discovery ?? Discovery(WorkspaceCatalogLoadResult.Available([new WorkspaceDto { Id = 41, Name = "Existing cloud" }])),
            regionalApiClient: RegionApiFixture.Create());

    private static ICloudWorkspaceDiscoveryService Discovery(WorkspaceCatalogLoadResult catalog) =>
        Proxy<ICloudWorkspaceDiscoveryService>((method, _) => Task.FromResult(catalog));

    private static IBackendSessionService SignedInBackend() => Proxy<IBackendSessionService>((method, _) => method.Name switch
    {
        nameof(IBackendSessionService.SignInWithMicrosoftAsync) or nameof(IBackendSessionService.SignInWithAppleAsync) or
            nameof(IBackendSessionService.SignInWithGoogleAsync) => Task.FromResult(new AuthSessionDto { User = new AuthUserDto { Id = 7 } }),
        nameof(IBackendSessionService.GetCurrentUserAsync) => Task.FromResult<AuthUserDto?>(new AuthUserDto { Id = 7 }),
        nameof(IBackendSessionService.GetRememberedUser) => new AuthUserDto { Id = 7 },
        _ => DefaultValue(method.ReturnType)
    });

    private static IClientBillingService Billing(ClientBillingSnapshot snapshot) =>
        Proxy<IClientBillingService>((method, _) => method.Name is nameof(IClientBillingService.RefreshCloudAsync) or nameof(IClientBillingService.RefreshAsync)
            ? Task.FromResult(snapshot) : DefaultValue(method.ReturnType));

    private static ICloudSessionReconciliationService Reconciliation() =>
        Proxy<ICloudSessionReconciliationService>((method, _) => method.Name == nameof(ICloudSessionReconciliationService.ReconcileAsync)
            ? Task.FromResult(WorkspaceCatalogState.Available) : DefaultValue(method.ReturnType));

    private static Task SignInAsync(AccountPlanViewModel viewModel, string provider = "Google") =>
        ((IAsyncRelayCommand)(provider switch
        {
            "Microsoft" => viewModel.SignInCloudWorkspaceCommand,
            "Apple" => viewModel.SignInAppleCloudWorkspaceCommand,
            _ => viewModel.SignInGoogleCloudWorkspaceCommand
        })).ExecuteAsync(null);

    [Theory]
    [InlineData("Google", false, false)]
    [InlineData("Microsoft", false, false)]
    [InlineData("Apple", false, false)]
    [InlineData("Google", true, false)]
    [InlineData("Microsoft", true, false)]
    [InlineData("Apple", true, false)]
    [InlineData("Google", false, true)]
    [InlineData("Google", true, true)]
    public async Task SignIn_OffersCorrectChoiceAfterResolutionWithoutUploadingOrSwitching(string provider, bool existingCloud, bool free)
    {
        var settings = new FakeSettingsService();
        var mode = new FakeWorkspaceDataModeService();
        var mutations = 0;
        var migration = Proxy<ILocalToCloudMigrationService>((method, _) => { if (method.Name != nameof(ILocalToCloudMigrationService.GetRecoveryAsync)) mutations++; return DefaultValue(method.ReturnType); });
        var snapshot = ActiveCloudSnapshot() with { State = free ? ClientBillingState.CloudOpen : ClientBillingState.Active };
        var catalog = WorkspaceCatalogLoadResult.Available(existingCloud ? [new WorkspaceDto { Id = 41 }] : []);
        var model = CreateViewModel(settings, mode, Billing(snapshot), Reconciliation(), migration, Discovery(catalog));
        var prompts = new List<CloudWorkspacePrompt>();
        model.CloudWorkspacePromptRequested += (_, prompt) =>
        {
            Assert.False(model.IsBillingBusy);
            Assert.False(model.IsCloudAccountResolving);
            Assert.True(model.IsCloudWorkspacePromptCurrent(prompt));
            prompts.Add(prompt);
        };

        await SignInAsync(model, provider);

        Assert.Equal(existingCloud ? CloudWorkspacePromptKind.UseExistingCloud : CloudWorkspacePromptKind.MoveLocalWorkspace, Assert.Single(prompts).Kind);
        Assert.Equal(existingCloud, model.ShowUseCloudWorkspace);
        Assert.Equal(!existingCloud, model.ShowSetUpCloudWorkspace);
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
        Assert.Equal(0, mutations);
        Assert.Equal(string.Empty, settings.Get("CloudMigration.CompletedAt", string.Empty));
    }

    [Theory]
    [InlineData(WorkspaceCatalogState.Unavailable)]
    [InlineData(WorkspaceCatalogState.SignInRequired)]
    [InlineData(WorkspaceCatalogState.AccessRequired)]
    [InlineData(WorkspaceCatalogState.EnvironmentAccessDenied)]
    public async Task DiscoveryFailure_IsNotTreatedAsEmptyCloud(WorkspaceCatalogState state)
    {
        var mode = new FakeWorkspaceDataModeService();
        var model = CreateViewModel(new FakeSettingsService(), mode, Billing(ActiveCloudSnapshot()), Reconciliation(),
            discovery: Discovery(WorkspaceCatalogLoadResult.Failure(state, "Cloud check failed.")));
        var prompts = 0;
        model.CloudWorkspacePromptRequested += (_, _) => prompts++;
        await SignInAsync(model);
        Assert.Equal(0, prompts);
        Assert.False(model.ShowSetUpCloudWorkspace);
        Assert.False(model.ShowUseCloudWorkspace);
        Assert.True(model.ShowCloudMigrationInfoBar);
        Assert.Equal(state == WorkspaceCatalogState.SignInRequired, model.ShowCloudSignIn);
        Assert.Equal("Cloud check failed.", model.CloudActionMessage);
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
    }

    [Theory]
    [InlineData(ClientBillingState.Unavailable)]
    [InlineData(ClientBillingState.Required)]
    [InlineData(ClientBillingState.EnvironmentAccessDenied)]
    public async Task UnverifiedAccess_DoesNotDiscoverOrPromptEvenWithOldMigrationMarker(ClientBillingState state)
    {
        var settings = new FakeSettingsService();
        settings.Set("CloudMigration.CompletedAt", "2026-08-23T00:00:00Z");
        var reads = 0;
        var discovery = Proxy<ICloudWorkspaceDiscoveryService>((_, _) => { reads++; return Task.FromResult(WorkspaceCatalogLoadResult.Available([])); });
        var model = CreateViewModel(settings, new FakeWorkspaceDataModeService(), Billing(ActiveCloudSnapshot() with { State = state }), Reconciliation(), discovery: discovery);
        await SignInAsync(model);
        Assert.Null(model.GetCloudWorkspacePrompt());
        Assert.False(model.ShowSetUpCloudWorkspace);
        Assert.False(model.ShowUseCloudWorkspace);
        Assert.Equal(0, reads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StayLocal_PreservesDataAndReminderAcrossSettingsReopenWithoutRepeatedPopup(bool existingCloud)
    {
        var settings = new FakeSettingsService();
        var mode = new FakeWorkspaceDataModeService();
        var discovery = Discovery(WorkspaceCatalogLoadResult.Available(existingCloud ? [new WorkspaceDto { Id = 41 }] : []));
        var model = CreateViewModel(settings, mode, Billing(ActiveCloudSnapshot()), Reconciliation(), discovery: discovery);
        await SignInAsync(model);
        model.RecordStayLocalAfterCloudSignIn();
        var reopened = CreateViewModel(settings, mode, Billing(ActiveCloudSnapshot()), Reconciliation(), discovery: discovery);
        var prompts = 0;
        reopened.CloudWorkspacePromptRequested += (_, _) => prompts++;
        await reopened.InitializeAsync();
        Assert.Equal(0, prompts);
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
        Assert.Equal(existingCloud, reopened.ShowUseCloudWorkspace);
        Assert.Equal(!existingCloud, reopened.ShowSetUpCloudWorkspace);
        Assert.True(reopened.ShowCloudMigrationInfoBar);
        Assert.False(reopened.IsCloudMigrationInfoDismissible);
        Assert.Contains(existingCloud ? "not uploaded" : "stored only on this device", reopened.CloudMigrationStatus);
    }

    [Fact]
    public async Task ExistingCloud_CanOpenOnFreshDeviceWithoutImportOrFakeMigrationMarker()
    {
        var settings = new FakeSettingsService();
        var mode = new FakeWorkspaceDataModeService();
        var imports = 0;
        var migration = Proxy<ILocalToCloudMigrationService>((method, _) => { if (method.Name != nameof(ILocalToCloudMigrationService.GetRecoveryAsync)) imports++; return DefaultValue(method.ReturnType); });
        var model = CreateViewModel(settings, mode, Billing(ActiveCloudSnapshot()), Reconciliation(), migration);
        await SignInAsync(model);
        await model.UseCloudWorkspaceCommand.ExecuteAsync(null);
        Assert.Equal(WorkspaceDataMode.Cloud, mode.CurrentMode);
        Assert.Equal(0, imports);
        Assert.Equal(string.Empty, settings.Get("CloudMigration.CompletedAt", string.Empty));
    }

    [Fact]
    public async Task CanceledDiscovery_CannotShowLatePrompt()
    {
        var completion = new TaskCompletionSource<WorkspaceCatalogLoadResult>();
        var started = new TaskCompletionSource();
        var discovery = Proxy<ICloudWorkspaceDiscoveryService>((_, _) => { started.TrySetResult(); return completion.Task; });
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), Billing(ActiveCloudSnapshot()), Reconciliation(), discovery: discovery);
        var prompts = 0;
        model.CloudWorkspacePromptRequested += (_, _) => prompts++;
        var signingIn = SignInAsync(model);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        model.CancelCloudSignInCommand.Execute(null);
        completion.SetResult(WorkspaceCatalogLoadResult.Available([new WorkspaceDto { Id = 41 }]));
        await signingIn;
        Assert.Equal(0, prompts);
        Assert.False(model.ShowUseCloudWorkspace);
    }

    [Fact]
    public async Task AccountChange_InvalidatesDisplayedChoice()
    {
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), Billing(ActiveCloudSnapshot()), Reconciliation());
        await SignInAsync(model);
        var prompt = Assert.IsType<CloudWorkspacePrompt>(model.GetCloudWorkspacePrompt());
        typeof(AccountPlanViewModel).GetMethod("ApplyCurrentUser", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(model, [new AuthUserDto { Id = 99 }]);
        Assert.False(model.IsCloudWorkspacePromptCurrent(prompt));
    }

    [Fact]
    public async Task AlreadyCloud_DoesNotPromptOrDiscover()
    {
        var mode = new FakeWorkspaceDataModeService();
        await mode.SetModeAsync(WorkspaceDataMode.Cloud);
        var reads = 0;
        var discovery = Proxy<ICloudWorkspaceDiscoveryService>((_, _) => { reads++; return Task.FromResult(WorkspaceCatalogLoadResult.Available([])); });
        var model = CreateViewModel(new FakeSettingsService(), mode, Billing(ActiveCloudSnapshot()), Reconciliation(), discovery: discovery);
        await SignInAsync(model);
        Assert.Null(model.GetCloudWorkspacePrompt());
        Assert.Equal(0, reads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReturningDevice_PromptsOnlyWhenCloudWorkspaceExists(bool existingCloud)
    {
        var settings = new FakeSettingsService();
        settings.Set("CloudMigration.CompletedAt", "2026-08-23T00:00:00Z");
        var model = CreateViewModel(settings, new FakeWorkspaceDataModeService(), Billing(ActiveCloudSnapshot()), Reconciliation(),
            migration: Proxy<ILocalToCloudMigrationService>((method, _) => method.Name == nameof(ILocalToCloudMigrationService.GetRecoveryAsync)
                ? Task.FromResult(new CloudMigrationRecovery(CloudMigrationRecoveryState.Completed, "Complete for this account.")) : DefaultValue(method.ReturnType)),
            discovery: Discovery(WorkspaceCatalogLoadResult.Available(existingCloud ? [new WorkspaceDto { Id = 41 }] : [])));
        var prompts = new List<CloudWorkspacePrompt>();
        model.CloudWorkspacePromptRequested += (_, prompt) => prompts.Add(prompt);
        await SignInAsync(model);
        Assert.False(model.ShowSetUpCloudWorkspace);
        Assert.Equal(existingCloud ? 1 : 0, prompts.Count);
        if (!existingCloud)
        {
            Assert.Equal("No active cloud workspace", model.WorkspaceDataModeStatus);
            Assert.Contains("No active cloud workspaces", model.WorkspaceDataModeDescription);
        }
    }

    [Fact]
    public async Task UnownedCompletionMarkerDoesNotHideNewAccountSetup()
    {
        var settings = new FakeSettingsService();
        settings.Set("CloudMigration.CompletedAt", "2026-08-23T00:00:00Z");
        var model = CreateViewModel(settings, new FakeWorkspaceDataModeService(), Billing(ActiveCloudSnapshot()), Reconciliation(),
            discovery: Discovery(WorkspaceCatalogLoadResult.Available([])));
        await SignInAsync(model);
        Assert.True(model.ShowSetUpCloudWorkspace);
        Assert.Equal(CloudWorkspacePromptKind.MoveLocalWorkspace, model.GetCloudWorkspacePrompt()!.Kind);
    }

    [Fact]
    public async Task DiscoveryException_ShowsSafeRecoveryWithoutImport()
    {
        var discovery = Proxy<ICloudWorkspaceDiscoveryService>((_, _) => throw new InvalidOperationException("sensitive internal details"));
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), Billing(ActiveCloudSnapshot()), Reconciliation(), discovery: discovery);
        await SignInAsync(model);
        Assert.Null(model.GetCloudWorkspacePrompt());
        Assert.DoesNotContain("sensitive", model.CloudActionMessage);
        Assert.Contains("Refresh cloud billing", model.CloudActionMessage);
        Assert.Contains("Refresh cloud billing", model.WorkspaceDataModeDescription);
        Assert.DoesNotContain("Move this device", model.WorkspaceDataModeDescription);
    }

    [Fact]
    public async Task ExistingCloud_DisappearingBeforeConfirmationDoesNotSwitchOrCreate()
    {
        var mode = new FakeWorkspaceDataModeService();
        var reads = 0;
        var discovery = Proxy<ICloudWorkspaceDiscoveryService>((_, _) => Task.FromResult(WorkspaceCatalogLoadResult.Available(
            ++reads == 1 ? [new WorkspaceDto { Id = 41 }] : [])));
        var model = CreateViewModel(new FakeSettingsService(), mode, Billing(ActiveCloudSnapshot()), Reconciliation(), discovery: discovery);
        await SignInAsync(model);
        Assert.True(model.ShowUseCloudWorkspace);
        await model.UseCloudWorkspaceCommand.ExecuteAsync(null);
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
        Assert.Contains("still using local data", model.CloudActionMessage);
    }

    [Fact]
    public async Task FirstMove_IsExplicitAndDoesNotRepeatOnStayLocal()
    {
        var mode = new FakeWorkspaceDataModeService();
        var settings = new FakeSettingsService();
        var uploads = 0;
        var migration = Proxy<ILocalToCloudMigrationService>((method, _) => method.Name switch
        {
            nameof(ILocalToCloudMigrationService.AnalyzeAsync) => Task.FromResult(new LocalCloudMigrationAnalysis()),
            nameof(ILocalToCloudMigrationService.UploadAsync) => Upload(),
            _ => DefaultValue(method.ReturnType)
        });
        Task<LocalCloudMigrationResult> Upload() { uploads++; return Task.FromResult(new LocalCloudMigrationResult { Success = true }); }
        var model = CreateViewModel(settings, mode, Billing(ActiveCloudSnapshot()), Reconciliation(), migration,
            Discovery(WorkspaceCatalogLoadResult.Available([])));
        await SignInAsync(model);
        Assert.Equal(0, uploads);
        model.RecordStayLocalAfterCloudSignIn();
        Assert.Equal(0, uploads);
        await ((IAsyncRelayCommand)model.SetUpCloudWorkspaceCommand).ExecuteAsync(null);
        Assert.Equal(1, uploads);
        Assert.Equal(WorkspaceDataMode.Cloud, mode.CurrentMode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FirstMove_RechecksCatalogAndRejectsChangedOrUnavailableTarget(bool workspaceAppears)
    {
        var mode = new FakeWorkspaceDataModeService();
        var reads = 0;
        var uploads = 0;
        var discovery = Proxy<ICloudWorkspaceDiscoveryService>((_, _) => Task.FromResult(++reads == 1
            ? WorkspaceCatalogLoadResult.Available([])
            : workspaceAppears ? WorkspaceCatalogLoadResult.Available([new WorkspaceDto { Id = 41 }])
                : WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.Unavailable, "Unavailable")));
        var migration = Proxy<ILocalToCloudMigrationService>((method, _) =>
        {
            if (method.Name == nameof(ILocalToCloudMigrationService.UploadAsync)) uploads++;
            return method.Name == nameof(ILocalToCloudMigrationService.AnalyzeAsync)
                ? Task.FromResult(new LocalCloudMigrationAnalysis()) : DefaultValue(method.ReturnType);
        });
        var model = CreateViewModel(new FakeSettingsService(), mode, Billing(ActiveCloudSnapshot()), Reconciliation(), migration, discovery);
        await SignInAsync(model);
        var oldPrompt = model.GetCloudWorkspacePrompt()!;
        await ((IAsyncRelayCommand)model.SetUpCloudWorkspaceCommand).ExecuteAsync(null);
        Assert.Equal(2, reads);
        Assert.Equal(0, uploads);
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
        Assert.False(model.ShowSetUpCloudWorkspace);
        Assert.Equal(workspaceAppears, model.ShowUseCloudWorkspace);
        Assert.False(model.IsCloudWorkspacePromptCurrent(oldPrompt));
        Assert.Contains("No local data was uploaded", model.CloudActionMessage);
        Assert.Contains(workspaceAppears ? "Use cloud workspace" : "Unavailable", model.CloudActionMessage);
    }

    [Fact]
    public async Task FirstMove_RechecksAccessAndRejectsUnavailableBilling()
    {
        var reads = 0;
        var uploads = 0;
        var mode = new FakeWorkspaceDataModeService();
        var billing = Proxy<IClientBillingService>((method, _) => method.Name == nameof(IClientBillingService.RefreshCloudAsync)
            ? Task.FromResult(++reads == 1 ? ActiveCloudSnapshot() : ActiveCloudSnapshot() with { State = ClientBillingState.Unavailable })
            : DefaultValue(method.ReturnType));
        var migration = Proxy<ILocalToCloudMigrationService>((method, _) =>
        {
            if (method.Name == nameof(ILocalToCloudMigrationService.UploadAsync)) uploads++;
            return method.Name == nameof(ILocalToCloudMigrationService.AnalyzeAsync)
                ? Task.FromResult(new LocalCloudMigrationAnalysis()) : DefaultValue(method.ReturnType);
        });
        var model = CreateViewModel(new FakeSettingsService(), mode, billing, Reconciliation(), migration,
            Discovery(WorkspaceCatalogLoadResult.Available([])));
        await SignInAsync(model);
        await ((IAsyncRelayCommand)model.SetUpCloudWorkspaceCommand).ExecuteAsync(null);
        Assert.Equal(0, uploads);
        Assert.False(model.ShowSetUpCloudWorkspace);
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
        Assert.Contains("Refresh cloud billing", model.CloudActionMessage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FirstMove_RejectsAccountChangeDuringAnalysisOrDiscovery(bool duringAnalysis)
    {
        var analysis = new TaskCompletionSource<LocalCloudMigrationAnalysis>();
        var catalog = new TaskCompletionSource<WorkspaceCatalogLoadResult>();
        var reads = 0;
        var uploads = 0;
        var mode = new FakeWorkspaceDataModeService();
        var discovery = Proxy<ICloudWorkspaceDiscoveryService>((_, _) => ++reads == 1
            ? Task.FromResult(WorkspaceCatalogLoadResult.Available([])) : catalog.Task);
        var migration = Proxy<ILocalToCloudMigrationService>((method, _) =>
        {
            if (method.Name == nameof(ILocalToCloudMigrationService.UploadAsync)) uploads++;
            return method.Name == nameof(ILocalToCloudMigrationService.AnalyzeAsync)
                ? duringAnalysis ? analysis.Task : Task.FromResult(new LocalCloudMigrationAnalysis())
                : DefaultValue(method.ReturnType);
        });
        var model = CreateViewModel(new FakeSettingsService(), mode, Billing(ActiveCloudSnapshot()), Reconciliation(), migration, discovery);
        await SignInAsync(model);
        var pending = ((IAsyncRelayCommand)model.SetUpCloudWorkspaceCommand).ExecuteAsync(null);
        ApplyCurrentUser(model, 99);
        analysis.SetResult(new LocalCloudMigrationAnalysis());
        catalog.SetResult(WorkspaceCatalogLoadResult.Available([]));
        await pending;
        Assert.Equal(0, uploads);
        Assert.Equal(duringAnalysis ? 1 : 2, reads);
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
        Assert.False(model.ShowSetUpCloudWorkspace);
    }

    [Theory]
    [InlineData("Google")]
    [InlineData("Microsoft")]
    [InlineData("Apple")]
    public async Task SignInCancellation_AbortsCatalogRequestAndCompletesWithoutWaitingForTimeout(string provider)
    {
        CancellationToken observedToken = default;
        async Task<WorkspaceCatalogLoadResult> WaitForCancellationAsync(CancellationToken token)
        {
            observedToken = token;
            await Task.Delay(Timeout.Infinite, token);
            return WorkspaceCatalogLoadResult.Available([]);
        }
        var discovery = Proxy<ICloudWorkspaceDiscoveryService>((_, args) => WaitForCancellationAsync((CancellationToken)args![0]!));
        var mode = new FakeWorkspaceDataModeService();
        var model = CreateViewModel(new FakeSettingsService(), mode, Billing(ActiveCloudSnapshot()), Reconciliation(), discovery: discovery);
        var prompts = 0;
        model.CloudWorkspacePromptRequested += (_, _) => prompts++;
        var pending = SignInAsync(model, provider);
        Assert.True(observedToken.CanBeCanceled);
        Assert.False(pending.IsCompleted);
        model.CancelCloudSignInCommand.Execute(null);
        await pending.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(observedToken.IsCancellationRequested);
        Assert.Equal(0, prompts);
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
        Assert.Equal("Sign-in canceled.", model.BillingActionMessage);
        Assert.False(model.IsCloudAccountResolving);
    }

    [Theory]
    [InlineData(WorkspaceCatalogState.SignInRequired)]
    [InlineData(WorkspaceCatalogState.AccessRequired)]
    [InlineData(WorkspaceCatalogState.EnvironmentAccessDenied)]
    [InlineData(WorkspaceCatalogState.Unavailable)]
    public async Task UseExistingCloud_PreservesDiscoveryRecoveryMessage(WorkspaceCatalogState state)
    {
        var reads = 0;
        var mode = new FakeWorkspaceDataModeService();
        var model = CreateViewModel(new FakeSettingsService(), mode, Billing(ActiveCloudSnapshot()), Reconciliation(),
            discovery: Proxy<ICloudWorkspaceDiscoveryService>((_, _) => Task.FromResult(++reads == 1
                ? WorkspaceCatalogLoadResult.Available([new WorkspaceDto { Id = 41 }])
                : WorkspaceCatalogLoadResult.Failure(state, "Specific catalog recovery message."))));
        await SignInAsync(model);
        await model.UseCloudWorkspaceCommand.ExecuteAsync(null);
        Assert.Equal("Specific catalog recovery message.", model.CloudActionMessage);
        Assert.Equal(state == WorkspaceCatalogState.SignInRequired, model.ShowCloudSignIn);
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstMove_ReconciliationExceptionRecoversWithoutReimport(bool discoveryAlsoFails)
    {
        var settings = new FakeSettingsService();
        var mode = new FakeWorkspaceDataModeService();
        var reads = 0;
        var reconciliations = 0;
        var uploads = 0;
        var model = CreateViewModel(settings, mode, Billing(ActiveCloudSnapshot()),
            Proxy<ICloudSessionReconciliationService>((method, _) => method.Name == nameof(ICloudSessionReconciliationService.ReconcileAsync)
                ? ++reconciliations == 1 ? Task.FromResult(WorkspaceCatalogState.Available)
                    : Task.FromException<WorkspaceCatalogState>(new InvalidOperationException("Synthetic reconciliation failure"))
                : DefaultValue(method.ReturnType)),
            Proxy<ILocalToCloudMigrationService>((method, _) => method.Name switch
            {
                nameof(ILocalToCloudMigrationService.AnalyzeAsync) => Task.FromResult(new LocalCloudMigrationAnalysis()),
                nameof(ILocalToCloudMigrationService.UploadAsync) => Upload(),
                _ => DefaultValue(method.ReturnType)
            }),
            Proxy<ICloudWorkspaceDiscoveryService>((_, _) => ++reads <= 2
                ? Task.FromResult(WorkspaceCatalogLoadResult.Available([]))
                : discoveryAlsoFails ? Task.FromException<WorkspaceCatalogLoadResult>(new InvalidOperationException("Synthetic discovery failure"))
                    : Task.FromResult(WorkspaceCatalogLoadResult.Available([new WorkspaceDto { Id = 41 }]))));
        Task<LocalCloudMigrationResult> Upload()
        {
            uploads++;
            settings.Set("CloudMigration.CompletedAt", "2026-09-11T00:00:00Z");
            return Task.FromResult(new LocalCloudMigrationResult { Success = true });
        }
        await SignInAsync(model);
        await ((IAsyncRelayCommand)model.SetUpCloudWorkspaceCommand).ExecuteAsync(null);
        Assert.Equal(1, uploads);
        Assert.Equal(3, reads);
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
        Assert.False(model.IsCloudWorkspaceTransitionRunning);
        Assert.False(model.IsBillingBusy);
        Assert.False(model.ShowSetUpCloudWorkspace);
        Assert.Equal(!discoveryAlsoFails, model.ShowUseCloudWorkspace);
        Assert.Contains(discoveryAlsoFails ? "could not be checked" : "could not be confirmed", model.CloudActionMessage);
    }

    [Fact]
    public async Task FirstMove_BlocksAccountOperationsAndInitializationUntilUploadFinishes()
    {
        var mode = new FakeWorkspaceDataModeService();
        var upload = new TaskCompletionSource<LocalCloudMigrationResult>();
        var backendCalls = 0;
        var backend = Proxy<IBackendSessionService>((method, _) =>
        {
            if (method.Name == "get_AuthenticationGeneration") return 0L;
            backendCalls++;
            return method.Name.StartsWith("SignInWith", StringComparison.Ordinal)
                ? Task.FromResult(new AuthSessionDto { User = new AuthUserDto { Id = 7 } })
                : DefaultValue(method.ReturnType);
        });
        var model = CreateViewModel(new FakeSettingsService(), mode, Billing(ActiveCloudSnapshot()), Reconciliation(),
            Proxy<ILocalToCloudMigrationService>((method, _) => method.Name switch
            {
                nameof(ILocalToCloudMigrationService.AnalyzeAsync) => Task.FromResult(new LocalCloudMigrationAnalysis()),
                nameof(ILocalToCloudMigrationService.UploadAsync) => upload.Task,
                _ => DefaultValue(method.ReturnType)
            }), Discovery(WorkspaceCatalogLoadResult.Available([])), backend);
        await SignInAsync(model);
        var callsBeforeUpload = backendCalls;
        var pending = ((IAsyncRelayCommand)model.SetUpCloudWorkspaceCommand).ExecuteAsync(null);
        Assert.True(model.IsCloudWorkspaceTransitionRunning);
        Assert.True(model.IsBillingBusy);
        Assert.False(model.CanSignOutCloudAccount);
        Assert.False(model.CanDeleteCloudAccount);
        Assert.False(model.ShowCloudSignIn);
        await SignInAsync(model, "Microsoft");
        await SignInAsync(model, "Google");
        await SignInAsync(model, "Apple");
        await model.SignOutCloudAccountCommand.ExecuteAsync(null);
        await model.InitializeAsync();
        Assert.Null(await model.DeleteCloudAccountAsync("synthetic", false));
        Assert.False(await model.SaveCloudWorkspacesLocallyForAccountDeletionAsync());
        Assert.Equal(callsBeforeUpload, backendCalls);
        Assert.Equal(7, model.CurrentUser!.Id);
        Assert.True(model.IsBillingBusy);
        upload.SetResult(new LocalCloudMigrationResult { Success = true });
        await pending;
        Assert.False(model.IsCloudWorkspaceTransitionRunning);
        Assert.False(model.IsBillingBusy);
        Assert.True(model.CanSignOutCloudAccount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstMove_IndeterminateUploadRefreshesCatalogWithoutRetry(bool recoveryAvailable)
    {
        var reads = 0;
        var uploads = 0;
        var mode = new FakeWorkspaceDataModeService();
        var model = CreateViewModel(new FakeSettingsService(), mode, Billing(ActiveCloudSnapshot()), Reconciliation(),
            Proxy<ILocalToCloudMigrationService>((method, _) => method.Name switch
            {
                nameof(ILocalToCloudMigrationService.AnalyzeAsync) => Task.FromResult(new LocalCloudMigrationAnalysis()),
                nameof(ILocalToCloudMigrationService.UploadAsync) => Upload(),
                _ => DefaultValue(method.ReturnType)
            }),
            Proxy<ICloudWorkspaceDiscoveryService>((_, _) => Task.FromResult(++reads <= 2
                ? WorkspaceCatalogLoadResult.Available([])
                : recoveryAvailable ? WorkspaceCatalogLoadResult.Available([new WorkspaceDto { Id = 41 }])
                    : WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.Unavailable, "Refresh cloud workspaces later."))));
        Task<LocalCloudMigrationResult> Upload()
        {
            uploads++;
            return Task.FromException<LocalCloudMigrationResult>(new HttpRequestException("Synthetic lost import response"));
        }
        await SignInAsync(model);
        await ((IAsyncRelayCommand)model.SetUpCloudWorkspaceCommand).ExecuteAsync(null);
        Assert.Equal(1, uploads);
        Assert.Equal(3, reads);
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
        Assert.False(model.ShowSetUpCloudWorkspace);
        Assert.Equal(recoveryAvailable, model.ShowUseCloudWorkspace);
        Assert.Contains(recoveryAvailable ? "may have uploaded" : "Refresh cloud", model.CloudActionMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstMove_ReturnedFailureRetainsMessageAndRefreshesRecovery(bool discoveryThrows)
    {
        var reads = 0;
        var uploads = 0;
        var mode = new FakeWorkspaceDataModeService();
        var model = CreateViewModel(new FakeSettingsService(), mode, Billing(ActiveCloudSnapshot()), Reconciliation(),
            Proxy<ILocalToCloudMigrationService>((method, _) => method.Name switch
            {
                nameof(ILocalToCloudMigrationService.AnalyzeAsync) => Task.FromResult(new LocalCloudMigrationAnalysis()),
                nameof(ILocalToCloudMigrationService.UploadAsync) => Upload(),
                _ => DefaultValue(method.ReturnType)
            }),
            Proxy<ICloudWorkspaceDiscoveryService>((_, _) => ++reads <= 2
                ? Task.FromResult(WorkspaceCatalogLoadResult.Available([]))
                : discoveryThrows ? Task.FromException<WorkspaceCatalogLoadResult>(new HttpRequestException("Synthetic unavailable catalog"))
                    : Task.FromResult(WorkspaceCatalogLoadResult.Available([new WorkspaceDto { Id = 41 }]))));
        Task<LocalCloudMigrationResult> Upload()
        {
            uploads++;
            return Task.FromResult(new LocalCloudMigrationResult { Success = false, Message = "Attachment verification failed. Resume this attempt." });
        }
        await SignInAsync(model);
        await ((IAsyncRelayCommand)model.SetUpCloudWorkspaceCommand).ExecuteAsync(null);
        Assert.Equal(1, uploads);
        Assert.Equal(3, reads);
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
        Assert.False(model.ShowSetUpCloudWorkspace);
        Assert.False(model.IsBillingBusy);
        Assert.Equal(!discoveryThrows, model.ShowUseCloudWorkspace);
        Assert.Equal("Attachment verification failed. Resume this attempt.", model.CloudActionMessage);
    }

    [Fact]
    public async Task FirstMove_FailedFreshAccessInvalidatesEarlierEmptyCatalog()
    {
        var refreshes = 0;
        var mode = new FakeWorkspaceDataModeService();
        var billing = Proxy<IClientBillingService>((method, _) => method.Name == nameof(IClientBillingService.RefreshCloudAsync)
            ? ++refreshes == 1 ? Task.FromResult(ActiveCloudSnapshot())
                : Task.FromException<ClientBillingSnapshot>(new HttpRequestException("Synthetic access failure"))
            : DefaultValue(method.ReturnType));
        var model = CreateViewModel(new FakeSettingsService(), mode, billing, Reconciliation(),
            Proxy<ILocalToCloudMigrationService>((method, _) => method.Name == nameof(ILocalToCloudMigrationService.AnalyzeAsync)
                ? Task.FromResult(new LocalCloudMigrationAnalysis())
                : method.Name == nameof(ILocalToCloudMigrationService.GetRecoveryAsync) ? DefaultValue(method.ReturnType)
                : throw new InvalidOperationException("Upload must not run")),
            Discovery(WorkspaceCatalogLoadResult.Available([])));
        await SignInAsync(model);
        Assert.True(model.ShowSetUpCloudWorkspace);
        await ((IAsyncRelayCommand)model.SetUpCloudWorkspaceCommand).ExecuteAsync(null);
        Assert.False(model.ShowSetUpCloudWorkspace);
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveCloudLocally_RediscoversExistingCloudAndOffersReturn(bool hasMigrationMarker)
    {
        var settings = new FakeSettingsService();
        if (hasMigrationMarker) settings.Set("CloudMigration.CompletedAt", "2026-09-11T00:00:00Z");
        var mode = new FakeWorkspaceDataModeService();
        await mode.SetModeAsync(WorkspaceDataMode.Cloud);
        var reads = 0;
        var model = CreateViewModel(settings, mode, Billing(ActiveCloudSnapshot()), Reconciliation(),
            discovery: Proxy<ICloudWorkspaceDiscoveryService>((_, _) =>
            {
                reads++;
                return Task.FromResult(WorkspaceCatalogLoadResult.Available([new WorkspaceDto { Id = 41 }]));
            }),
            offboarding: Proxy<ICloudToLocalOffboardingService>((method, _) => method.Name == "GetLocalRecovery" ? null : SaveLocally()));
        async Task<LocalCloudMigrationResult> SaveLocally()
        {
            await mode.SetModeAsync(WorkspaceDataMode.Local);
            return new LocalCloudMigrationResult { Success = true, Message = "Saved locally." };
        }
        await SignInAsync(model);
        Assert.Equal(0, reads);
        await model.SaveCloudWorkspacesLocallyCommand.ExecuteAsync(null);
        Assert.Equal(1, reads);
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
        Assert.True(model.ShowUseCloudWorkspace);
        Assert.False(model.ShowSetUpCloudWorkspace);
        Assert.Equal("Saved locally.", model.CloudActionMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UseExistingCloud_FailedFreshAccessInvalidatesOldChoice(bool requestThrows)
    {
        var reads = 0;
        var mode = new FakeWorkspaceDataModeService();
        var billing = Proxy<IClientBillingService>((method, _) => method.Name == nameof(IClientBillingService.RefreshCloudAsync)
            ? ++reads == 1 ? Task.FromResult(ActiveCloudSnapshot())
                : requestThrows ? Task.FromException<ClientBillingSnapshot>(new HttpRequestException("Synthetic outage"))
                    : Task.FromResult(ActiveCloudSnapshot() with { State = ClientBillingState.Unavailable })
            : DefaultValue(method.ReturnType));
        var model = CreateViewModel(new FakeSettingsService(), mode, billing, Reconciliation());
        await SignInAsync(model);
        var oldPrompt = model.GetCloudWorkspacePrompt()!;
        Assert.True(model.ShowUseCloudWorkspace);
        await model.UseCloudWorkspaceCommand.ExecuteAsync(null);
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
        Assert.False(model.ShowUseCloudWorkspace);
        Assert.False(model.ShowSetUpCloudWorkspace);
        Assert.False(model.IsCloudWorkspacePromptCurrent(oldPrompt));
        Assert.Null(model.GetCloudWorkspacePrompt());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreservedMove_OffersResumeAndHandoffEvenAfterCloudModeWasSet(bool cloudMode)
    {
        var mode = new FakeWorkspaceDataModeService();
        if (cloudMode) await mode.SetModeAsync(WorkspaceDataMode.Cloud);
        var uploads = 0;
        var migration = Proxy<ILocalToCloudMigrationService>((method, _) => method.Name switch
        {
            nameof(ILocalToCloudMigrationService.GetRecoveryAsync) => Task.FromResult(new CloudMigrationRecovery(CloudMigrationRecoveryState.ResumeAvailable, "Original snapshot preserved.")),
            nameof(ILocalToCloudMigrationService.AnalyzeAsync) => throw new Xunit.Sdk.XunitException("Resume must not re-export changed local data."),
            nameof(ILocalToCloudMigrationService.UploadAsync) => Upload(),
            _ => DefaultValue(method.ReturnType)
        });
        Task<LocalCloudMigrationResult> Upload()
        {
            uploads++;
            return Task.FromResult(new LocalCloudMigrationResult { Success = true });
        }
        var model = CreateViewModel(new FakeSettingsService(), mode, Billing(ActiveCloudSnapshot()), Reconciliation(), migration,
            Discovery(WorkspaceCatalogLoadResult.Available([new WorkspaceDto { Id = 101 }])));
        var prompts = new List<CloudWorkspacePrompt>();
        model.CloudWorkspacePromptRequested += (_, prompt) => prompts.Add(prompt);
        await SignInAsync(model);
        Assert.True(model.HasPendingCloudMigration);
        Assert.True(model.ShowSetUpCloudWorkspace);
        Assert.Equal("Resume cloud move", model.MoveWorkspaceToCloudButtonText);
        Assert.False(model.ShowUseCloudWorkspace);
        Assert.Equal(CloudWorkspacePromptKind.MoveLocalWorkspace, model.GetCloudWorkspacePrompt()!.Kind);
        Assert.Equal(CloudWorkspacePromptKind.MoveLocalWorkspace, Assert.Single(prompts).Kind);
        await ((IAsyncRelayCommand)model.SetUpCloudWorkspaceCommand).ExecuteAsync(null);
        Assert.Equal(1, uploads);
        Assert.Equal(WorkspaceDataMode.Cloud, mode.CurrentMode);
        Assert.False(model.IsCloudWorkspaceTransitionRunning);
        await model.StayLocalAfterPendingCloudMoveAsync();
        Assert.Equal(WorkspaceDataMode.Local, mode.CurrentMode);
        Assert.True(model.HasPendingCloudMigration);
        Assert.Equal(1, uploads);
        Assert.Contains("snapshot is preserved", model.CloudActionMessage);
    }

    [Theory]
    [InlineData(CloudMigrationRecoveryState.DifferentOwner)]
    [InlineData(CloudMigrationRecoveryState.RecoveryRequired)]
    public async Task UnownedOrLegacyAttempt_DoesNotOfferNewMove(CloudMigrationRecoveryState state)
    {
        var migration = Proxy<ILocalToCloudMigrationService>((method, _) => method.Name == nameof(ILocalToCloudMigrationService.GetRecoveryAsync)
            ? Task.FromResult(new CloudMigrationRecovery(state, "Preserve the existing archive."))
            : throw new Xunit.Sdk.XunitException("No migration action is allowed."));
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(), Billing(ActiveCloudSnapshot()), Reconciliation(), migration,
            Discovery(WorkspaceCatalogLoadResult.Available([])));
        await SignInAsync(model);
        Assert.False(model.ShowSetUpCloudWorkspace);
        Assert.False(model.HasPendingCloudMigration);
        Assert.Contains("Preserve", model.CloudActionMessage);
    }

    private static ILocalToCloudMigrationService SuccessfulMigration() =>
        Proxy<ILocalToCloudMigrationService>((method, _) => method.Name switch
        {
            nameof(ILocalToCloudMigrationService.AnalyzeAsync) => Task.FromResult(new LocalCloudMigrationAnalysis()),
            nameof(ILocalToCloudMigrationService.UploadAsync) => Task.FromResult(new LocalCloudMigrationResult
            {
                Success = true,
                Message = "Cloud data uploaded."
            }),
            _ => DefaultValue(method.ReturnType)
        });

    private static async Task InvokeSetUpCloudWorkspaceAsync(AccountPlanViewModel viewModel)
    {
        var task = (Task)typeof(AccountPlanViewModel)
            .GetMethod("SetUpCloudWorkspaceAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(viewModel, null)!;
        await task;
    }

    private static ClientBillingSnapshot ActiveCloudSnapshot() =>
        new(
            ClientBillingState.Active,
            "Personal",
            "Cloud workspace access is active.",
            null,
            new BillingEntitlementsDto("kanban_tasker", "7", "personal_monthly", "active",
                new Dictionary<string, object?> { ["workspace_access"] = true, ["attachments.enabled"] = true }),
            null,
            null,
            null,
            [],
            [],
            true,
            true,
            true,
            null,
            null,
            null);

    private static void ApplyCurrentUser(AccountPlanViewModel viewModel, int userId = 7) =>
        typeof(AccountPlanViewModel)
            .GetMethod("ApplyCurrentUser", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(viewModel, [new AuthUserDto { Id = userId }]);

    private static T Stub<T>() where T : class => Proxy<T>((method, _) => DefaultValue(method.ReturnType));

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, ConfigurableProxy>();
        ((ConfigurableProxy)(object)proxy).Handler = handler;
        return proxy;
    }

    private static object? DefaultValue(Type returnType)
    {
        if (returnType == typeof(Task<CloudMigrationRecovery>))
            return Task.FromResult(new CloudMigrationRecovery(CloudMigrationRecoveryState.None, string.Empty));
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
            var result = resultType.IsValueType ? Activator.CreateInstance(resultType) : null;
            return typeof(Task)
                .GetMethod(nameof(Task.FromResult))!
                .MakeGenericMethod(resultType)
                .Invoke(null, [result]);
        }

        return returnType.IsValueType ? Activator.CreateInstance(returnType) : null;
    }

    public class ConfigurableProxy : DispatchProxy
    {
        public required Func<MethodInfo, object?[]?, object?> Handler { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var result = Handler(targetMethod!, args);
            if (targetMethod!.Name == nameof(IBackendSessionService.CommitAccountState))
                ((Action)args![2]!).Invoke();
            if (targetMethod!.Name == nameof(ILocalToCloudMigrationService.UploadAsync) && args?.FirstOrDefault() is Func<CancellationToken, Task> handoff)
                return FinishHandoffAsync((Task<LocalCloudMigrationResult>)result!, handoff);
            return result;
        }

        private static async Task<LocalCloudMigrationResult> FinishHandoffAsync(Task<LocalCloudMigrationResult> operation, Func<CancellationToken, Task> handoff)
        {
            var result = await operation;
            if (result.Success) await handoff(CancellationToken.None);
            return result;
        }
    }

    private sealed class FakeSettingsService : ISettingsService
    {
        private readonly Dictionary<string, object?> _values = [];

        public event EventHandler<string>? SettingChanged;

        public T Get<T>(string key, T defaultValue) =>
            _values.TryGetValue(key, out var value) && value is T typed ? typed : defaultValue;

        public void Set<T>(string key, T value)
        {
            _values[key] = value;
            SettingChanged?.Invoke(this, key);
        }
    }

    private sealed class FakeWorkspaceDataModeService : IWorkspaceDataModeService
    {
        public event EventHandler? ModeChanged;

        public WorkspaceDataMode CurrentMode { get; private set; } = WorkspaceDataMode.Local;
        public bool IsCloudMode => CurrentMode == WorkspaceDataMode.Cloud;

        public Task SetModeAsync(WorkspaceDataMode mode)
        {
            CurrentMode = mode;
            ModeChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public string GetSelectedWorkspaceSettingKey() =>
            IsCloudMode ? "WorkspaceSelection.CloudSelectedWorkspaceId" : "WorkspaceSelection.LocalSelectedWorkspaceId";
    }

    private static IBackendSessionService IndependentSession() =>
        Proxy<IBackendSessionService>((method, _) => method.Name switch
        {
            "get_UsesServerSignIn" => true,
            nameof(IBackendSessionService.GetCurrentUserAsync) => Task.FromResult<AuthUserDto?>(new AuthUserDto { Id = 7 }),
            nameof(IBackendSessionService.GetRememberedUser) => new AuthUserDto { Id = 7 },
            _ => DefaultValue(method.ReturnType)
        });

    [Theory]
    [InlineData(true, 100)]
    [InlineData(false, 100)]
    [InlineData(true, 0)]
    [InlineData(false, 0)]
    public async Task UnmeteredServerKeepsAccountStorageUnderWorkspace(bool cloud, long limit)
    {
        var mode = new FakeWorkspaceDataModeService();
        if (cloud) await mode.SetModeAsync(WorkspaceDataMode.Cloud);
        var snapshot = ActiveCloudSnapshot() with
        {
            State = ClientBillingState.CloudOpen,
            Title = "Self-hosted workspace",
            Message = "Workspace access is managed by your server.",
            HasAiAssistant = false,
            Status = new("example", "7", null, "disabled", null, false, null, "disabled"),
            Entitlements = new("example", "7", null, "disabled", new Dictionary<string, object?>
            {
                ["workspace_access"] = true,
                ["attachments.enabled"] = true
            }),
            StorageUsage = new(10, 0, limit, limit == 0 ? 0 : 90, true, limit == 0 ? 0 : 10)
        };
        var lifecycle = 0;
        var refreshes = 0;
        var billing = Proxy<IClientBillingService>((method, _) =>
        {
            if (method.Name == nameof(IClientBillingService.SyncLifecycleAsync)) lifecycle++;
            if (method.Name is nameof(IClientBillingService.RefreshCloudAsync) or nameof(IClientBillingService.RefreshAsync))
            {
                refreshes++;
                return Task.FromResult(snapshot);
            }
            return DefaultValue(method.ReturnType);
        });
        var model = CreateViewModel(new FakeSettingsService(), mode, billing, Reconciliation(), backend: IndependentSession());
        await model.InitializeAsync(false);
        var initial = refreshes;
        await ((IAsyncRelayCommand)model.RefreshBillingStatusCommand).ExecuteAsync(null);

        Assert.True(refreshes > initial);
        Assert.Equal(0, lifecycle);
        Assert.Equal("Account", model.AccountTitle);
        Assert.False(model.ShowCommerce || model.ShowActiveBillingCard || model.ShowUsagePlaceholder
            || model.ShowPlanPlaceholder || model.ShowCreditPacks || model.ShowBillingManagement
            || model.ShowCloudPlanComparison || model.ShowPendingPaymentNotice);
        Assert.True(model.ShowWorkspaceStorage && model.ShowAccountDeletionCard);
        Assert.False(model.ShowUsageStorage);
        Assert.Equal(limit == 0 ? "10 B used" : "10 B of 100 B used", model.BillingStorageSummary);
        Assert.Equal(limit != 0, model.ShowStoragePercentage);
        if (limit == 0) Assert.Contains("No storage quota", model.BillingStorageDetail);
        Assert.True(model.ShowWorkspaceDataModeCard);
    }

    [Fact]
    public async Task IndependentRefreshFailureKeepsNeutralRetry()
    {
        var snapshot = ActiveCloudSnapshot() with
        {
            State = ClientBillingState.Unavailable, HasWorkspaceAccess = false, HasAiAssistant = false,
            Title = "Cloud backend unavailable", Message = "Billing unavailable"
        };
        var model = CreateViewModel(new FakeSettingsService(), new FakeWorkspaceDataModeService(),
            Billing(snapshot), Reconciliation(), backend: IndependentSession());
        await model.InitializeAsync(false);
        Assert.False(model.ShowCommerce);
        Assert.True(model.ShowUnavailableBillingCard);
        Assert.Equal("Access unavailable", model.AccessUnavailableHeader);
        Assert.DoesNotContain("billing", model.BillingStatus, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("billing", model.BillingActionMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task IndependentRefreshFailureDoesNotRestoreCachedCommerce()
    {
        var settings = new FakeSettingsService();
        var prior = ActiveCloudSnapshot() with { IndependentPlanName = "Old server plan" };
        var mode = new FakeWorkspaceDataModeService();
        await mode.SetModeAsync(WorkspaceDataMode.Cloud);
        AccountPlanViewModel Create(ClientBillingSnapshot snapshot) =>
            CreateViewModel(settings, mode, Billing(snapshot), Reconciliation(),
                backend: IndependentSession(), configuredBackendUrl: "https://one.invalid");

        var first = Create(prior);
        await first.InitializeAsync(false);
        Assert.True(first.ShowCommerce);
        var model = Create(prior with
        {
            State = ClientBillingState.Unavailable, HasWorkspaceAccess = false, HasAiAssistant = false,
            Title = "Cloud backend unavailable", Message = "Backend unavailable"
        });
        await model.InitializeAsync(false);
        Assert.False(model.ShowCommerce || model.ShowActiveBillingCard || model.ShowBillingManagement || model.ShowCreditPacks);
        Assert.True(model.ShowUnavailableBillingCard);
        Assert.Equal("Access unavailable", model.AccessUnavailableHeader);
        Assert.DoesNotContain("billing", model.BillingStatus, StringComparison.OrdinalIgnoreCase);

        var current = Create(prior with { State = ClientBillingState.CloudOpen });
        await current.InitializeAsync(false);
        Assert.False(current.ShowCommerce || current.ShowActiveBillingCard);
    }
}
