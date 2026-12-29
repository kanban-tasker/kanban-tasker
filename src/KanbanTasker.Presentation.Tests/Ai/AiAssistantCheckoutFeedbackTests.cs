using System.Reflection;
using CommunityToolkit.Mvvm.Input;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class AiAssistantCheckoutFeedbackTests
{
    [Fact]
    public async Task ServerSignInNeverOpensHostedCheckoutForAnAdvertisedCreditPack()
    {
        var backend = Stub<IBackendSessionService>();
        ((Proxy)(object)backend).ServerSignIn = true;
        var billing = Stub<IClientBillingService>();
        var proxy = (Proxy)(object)billing;
        proxy.Cloud = true;
        var plan = new BillingPlanOption(new("credits", "Credits", null, "once", "USD", 499, null),
            "credits", "Credits", "once", "$4.99", "", "Buy credits", false, true, 500, true);
        proxy.Refresh = Task.FromResult(ClientBillingSnapshot.LocalOpen() with
        {
            State = ClientBillingState.Active, IsCloudStatus = true, HasAiAssistant = true, CreditPacks = [plan]
        });
        var model = new AiAssistantViewModel(RegionApiFixture.Create(), Stub<IAiAssistantService>(),
            Stub<IAiToolExecutor>(), Stub<ILocalOpenAiCredentialService>(), new ConfigurationBuilder().Build(),
            billing, Stub<IBillingCheckoutReturnCoordinator>(), Stub<INavigationService>(),
            Stub<IAiWorkspaceContextProvider>(), Stub<IWorkspaceSelectionService>(),
            Stub<ITaskActivityRefreshNotifier>(), Stub<IClientAiConversationStore>(), backend);

        await model.StartCreditCheckoutCommand.ExecuteAsync(plan);
        Assert.Equal("View account", model.AccountActionLabel);
        Assert.True(model.ShowCreditWallet);
        Assert.Empty(model.CreditPacks);
        Assert.False(model.ShowCreditPacks);
        Assert.False(model.StartCreditCheckoutCommand.CanExecute(plan));
        Assert.Equal(0, proxy.CheckoutCalls);
    }

    [Theory]
    [InlineData(AiAvailabilityDto.Unsupported, false)]
    [InlineData(AiAvailabilityDto.Unverified, false)]
    [InlineData(AiAvailabilityDto.Unavailable, false)]
    [InlineData(AiAvailabilityDto.Unsupported, true)]
    [InlineData(AiAvailabilityDto.Unverified, true)]
    [InlineData(AiAvailabilityDto.Unavailable, true)]
    public async Task RegionalDenialPreservesDraftAndDoesNotWriteConversation(string reason, bool independent)
    {
        var backend = Stub<IBackendSessionService>();
        ((Proxy)(object)backend).ServerSignIn = independent;
        var billing = Stub<IClientBillingService>();
        var conversations = Stub<IClientAiConversationStore>();
        var model = new AiAssistantViewModel(RegionApiFixture.Create(new(false, reason, "test")), Stub<IAiAssistantService>(),
            Stub<IAiToolExecutor>(), Stub<ILocalOpenAiCredentialService>(), new ConfigurationBuilder().Build(),
            billing, Stub<IBillingCheckoutReturnCoordinator>(), Stub<INavigationService>(),
            Stub<IAiWorkspaceContextProvider>(), Stub<IWorkspaceSelectionService>(),
            Stub<ITaskActivityRefreshNotifier>(), conversations, backend);
        model.Prompt = "Keep my draft";

        await ((IAsyncRelayCommand)model.SendCommand).ExecuteAsync(null);

        Assert.Equal("Keep my draft", model.Prompt);
        Assert.Equal(!independent && reason != AiAvailabilityDto.Unavailable,
            model.RegionalNotice.Contains("credits", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, ((Proxy)(object)conversations).ConversationWrites);
        Assert.False(model.IsRegionAvailable);
        Assert.False(model.ShowCreditPacks);
        Assert.False(model.IsBusy);
    }

    [Theory]
    [InlineData("success")]
    [InlineData("locked")]
    [InlineData("error")]
    [InlineData("accountChanged")]
    [InlineData("changedPlan")]
    public async Task BackgroundBalanceRefreshKeepsCheckoutStableAndDoesNotReleaseAnActiveCheckout(string outcome)
    {
        var backend = Stub<IBackendSessionService>();
        var session = (Proxy)(object)backend;
        var billing = Stub<IClientBillingService>();
        var proxy = (Proxy)(object)billing;
        proxy.Cloud = true;
        var plan = new BillingPlanOption(new("credits", "Credits", null, "once", "USD", 499,
            new Dictionary<string, object?> { ["credits"] = 500, ["enabled"] = true }),
            "credits", "Credits", "once", "$4.99", "", "Buy credits", false, true, 500, true);
        var snapshot = ClientBillingSnapshot.LocalOpen() with
        {
            State = ClientBillingState.Active, IsCloudStatus = true, CreditPacks = [plan]
        };
        proxy.Refresh = Task.FromResult(snapshot);
        var model = new AiAssistantViewModel(RegionApiFixture.Create(), Stub<IAiAssistantService>(),
            Stub<IAiToolExecutor>(), Stub<ILocalOpenAiCredentialService>(), new ConfigurationBuilder().Build(),
            billing, Stub<IBillingCheckoutReturnCoordinator>(), Stub<INavigationService>(),
            Stub<IAiWorkspaceContextProvider>(), Stub<IWorkspaceSelectionService>(),
            Stub<ITaskActivityRefreshNotifier>(), Stub<IClientAiConversationStore>(), backend);
        var changes = 0;
        model.CreditPacks.CollectionChanged += (_, _) => changes++;
        var read = new TaskCompletionSource<ClientBillingSnapshot>();
        proxy.Refresh = read.Task;
        var pending = (Task)typeof(AiAssistantViewModel).GetMethod("RefreshBillingCoreAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(model, [true])!;
        Assert.False(model.IsBillingBusy);
        Assert.False(model.IsCheckingCloudAccess);
        Assert.True(model.StartCreditCheckoutCommand.CanExecute(plan));
        Assert.Same(plan, Assert.Single(model.CreditPacks));

        var checkout = new TaskCompletionSource<string>();
        proxy.Checkout = checkout.Task;
        var purchase = model.StartCreditCheckoutCommand.ExecuteAsync(plan);
        Assert.True(model.IsBillingBusy);
        Assert.False(model.StartCreditCheckoutCommand.CanExecute(plan));
        if (outcome == "accountChanged") session.Generation++;
        if (outcome == "error") read.SetException(new InvalidOperationException("Synthetic wallet read failure"));
        else
        {
            var freshPlan = System.Text.Json.JsonSerializer.Deserialize<BillingPlanOption>(System.Text.Json.JsonSerializer.Serialize(plan))!;
            Assert.NotSame(plan.Plan.Features, freshPlan.Plan.Features);
            if (outcome == "changedPlan") freshPlan = freshPlan with { PriceText = "$5.99", Plan = freshPlan.Plan with { UnitAmount = 599 } };
            read.SetResult(snapshot with { State = outcome == "locked" ? ClientBillingState.Required : ClientBillingState.Active, CreditPacks = [freshPlan] });
        }
        await pending;
        Assert.True(model.IsBillingBusy);
        Assert.False(model.StartCreditCheckoutCommand.CanExecute(plan));
        if (outcome == "changedPlan")
        {
            Assert.True(changes > 0);
            Assert.Equal("$5.99", Assert.Single(model.CreditPacks).PriceText);
        }
        else Assert.Equal(0, changes);
        Assert.Equal(outcome == "locked", model.ShowAssistantUnavailableCard);
        Assert.Equal(outcome == "error", model.HasInteractionNotice);
        checkout.SetResult("Checkout opened");
        await purchase;
        Assert.False(model.IsBillingBusy);
        Assert.Equal(1, proxy.CheckoutCalls);
    }

    [Theory]
    [InlineData("list", false)]
    [InlineData("delete", false)]
    [InlineData("deleteAll", false)]
    [InlineData("action", false)]
    [InlineData("list", true)]
    [InlineData("delete", true)]
    [InlineData("deleteAll", true)]
    [InlineData("action", true)]
    public async Task LateHistoryAndActionResultsCannotPublishIntoReplacementSession(string operation, bool sameAccount)
    {
        var backend = Stub<IBackendSessionService>();
        var session = (Proxy)(object)backend;
        var billing = Stub<IClientBillingService>();
        ((Proxy)(object)billing).Cloud = true;
        var conversations = Stub<IPagedConversationStore>();
        var store = (Proxy)(object)conversations;
        var row = new AiConversationSummaryDto { Id = 10, Title = "Original conversation" };
        store.History = Task.FromResult<IReadOnlyList<AiConversationSummaryDto>>([row]);
        var model = new AiAssistantViewModel(RegionApiFixture.Create(), Stub<IAiAssistantService>(),
            Stub<IAiToolExecutor>(), Stub<ILocalOpenAiCredentialService>(), new ConfigurationBuilder().Build(),
            billing, Stub<IBillingCheckoutReturnCoordinator>(), Stub<INavigationService>(),
            Stub<IAiWorkspaceContextProvider>(), Stub<IWorkspaceSelectionService>(),
            Stub<ITaskActivityRefreshNotifier>(), conversations, backend);
        Assert.Single(model.Conversations);
        var list = new TaskCompletionSource<IReadOnlyList<AiConversationSummaryDto>>();
        var delete = new TaskCompletionSource();
        var action = new TaskCompletionSource<ExecuteAiConversationActionResponseDto>();
        store.History = list.Task;
        store.Delete = delete.Task;
        store.Execution = action.Task;
        typeof(AiAssistantViewModel).GetProperty(nameof(model.SelectedConversation))!.SetValue(model, row);
        typeof(AiAssistantViewModel).GetMethod("SetPendingActions", BindingFlags.NonPublic | BindingFlags.Instance,
            [typeof(IReadOnlyList<AiConversationActionDto>)])!.Invoke(model, [new List<AiConversationActionDto>
            { new() { Id = 20, Name = "fixture", Arguments = System.Text.Json.JsonSerializer.SerializeToElement(new { }), Status = "pending" } }]);
        var pendingAction = Assert.Single(model.PendingActions);
        Task pending = operation switch
        {
            "list" => (Task)typeof(AiAssistantViewModel).GetMethod("LoadConversationsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model, null)!,
            "delete" => model.DeleteConversationCommand.ExecuteAsync(row),
            "deleteAll" => model.DeleteCloudHistoryCommand.ExecuteAsync(model.CaptureCloudHistoryAccount()),
            _ => model.ApplyPendingActionCommand.ExecuteAsync(pendingAction)
        };
        Assert.Equal(new ClientBillingAccountContext(7, 0), store.HistoryOwner);
        Assert.Equal(WorkspaceDataMode.Cloud, store.HistoryMode);
        session.AccountId = sameAccount ? 7 : 99;
        session.Generation++;
        model.Status = "New session feedback";
        list.SetResult([new() { Id = 99, Title = "Late private history" }]);
        delete.SetResult();
        action.SetResult(new() { Action = new() { Status = "applied" }, Result = new() { Success = true, Content = "Old action" } });
        await pending;
        Assert.Same(row, Assert.Single(model.Conversations));
        Assert.False(pendingAction.IsApplied);
        Assert.Equal("New session feedback", model.Status);
        var calls = store.HistoryCalls;
        await model.DeleteConversationCommand.ExecuteAsync(row);
        await model.ApplyPendingActionCommand.ExecuteAsync(pendingAction);
        await model.DeleteCloudHistoryCommand.ExecuteAsync(new ClientBillingAccountContext(7, 0));
        Assert.Equal(calls, store.HistoryCalls);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task LateQuoteCannotPublishOrSendForReplacementAccount(bool send, bool sameAccount)
    {
        var backend = Stub<IBackendSessionService>();
        var session = (Proxy)(object)backend;
        var billing = Stub<IClientBillingService>();
        var billingProxy = (Proxy)(object)billing;
        billingProxy.Cloud = true;
        var quote = new TaskCompletionSource<BillingUsageQuoteResponseDto>();
        billingProxy.Quote = quote.Task;
        var conversations = Stub<IClientAiConversationStore>();
        var model = new AiAssistantViewModel(RegionApiFixture.Create(), Stub<IAiAssistantService>(),
            Stub<IAiToolExecutor>(), Stub<ILocalOpenAiCredentialService>(), new ConfigurationBuilder().Build(),
            billing, Stub<IBillingCheckoutReturnCoordinator>(), Stub<INavigationService>(),
            Stub<IAiWorkspaceContextProvider>(), Stub<IWorkspaceSelectionService>(),
            Stub<ITaskActivityRefreshNotifier>(), conversations, backend);
        typeof(AiAssistantViewModel).GetProperty(nameof(model.PresentationMode))!.SetValue(model, AiBillingPresentationMode.Metered);
        model.Prompt = "Disposable quote ownership test";
        var pending = ((IAsyncRelayCommand)(send ? model.SendCommand : model.EstimateCommand)).ExecuteAsync(null);
        await billingProxy.QuoteStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new ClientBillingAccountContext(7, 0), billingProxy.QuoteOwner);
        session.AccountId = sameAccount ? 7 : 99;
        session.Generation++;
        model.QuoteStatus = "Current estimate feedback";
        model.Status = "Current account feedback";
        quote.SetResult(new("kanban", "ai", "credits", "test", 1, 10, true, 0, null));
        await pending;
        Assert.False(model.HasQuote);
        Assert.Equal("Current estimate feedback", model.QuoteStatus);
        Assert.Equal("Current account feedback", model.Status);
        Assert.Equal(0, ((Proxy)(object)conversations).ConversationWrites);
    }

    [Theory]
    [InlineData(false, "snapshot")]
    [InlineData(false, "failure")]
    [InlineData(false, "ownerChanged")]
    [InlineData(true, "snapshot")]
    [InlineData(true, "failure")]
    [InlineData(true, "ownerChanged")]
    public async Task BillingRefreshCannotPublishIntoReplacementSession(bool sameAccount, string outcome)
    {
        var completion = new TaskCompletionSource<ClientBillingSnapshot>();
        var backend = Stub<IBackendSessionService>();
        var session = (Proxy)(object)backend;
        var billing = Stub<IClientBillingService>();
        var billingProxy = (Proxy)(object)billing;
        billingProxy.Cloud = true;
        billingProxy.Refresh = completion.Task;
        var model = new AiAssistantViewModel(RegionApiFixture.Create(), Stub<IAiAssistantService>(),
            Stub<IAiToolExecutor>(), Stub<ILocalOpenAiCredentialService>(), new ConfigurationBuilder().Build(),
            billing, Stub<IBillingCheckoutReturnCoordinator>(), Stub<INavigationService>(),
            Stub<IAiWorkspaceContextProvider>(), Stub<IWorkspaceSelectionService>(),
            Stub<ITaskActivityRefreshNotifier>(), Stub<IClientAiConversationStore>(), backend);
        var pending = ((IAsyncRelayCommand)model.RefreshBillingCommand).ExecuteAsync(null);
        Assert.True(model.IsCheckingCloudAccess);
        Assert.True(model.IsBillingBusy);
        session.AccountId = sameAccount ? 7 : 99;
        session.Generation++;
        model.Status = "Current account feedback";
        if (outcome == "failure") completion.SetException(new OperationCanceledException("Old owner"));
        else if (outcome == "ownerChanged") completion.SetException(new ClientBillingAccountChangedException("Old owner"));
        else completion.SetResult(ClientBillingSnapshot.LocalOpen());
        await pending;
        Assert.Equal("Current account feedback", model.Status);
        Assert.False(model.IsBillingBusy);
        Assert.False(model.IsCheckingCloudAccess);
        Assert.Equal("Current account feedback", model.AssistantStatusText);
        Assert.True(model.ShowAssistantUnavailableCard);

        var replacement = new TaskCompletionSource<ClientBillingSnapshot>();
        billingProxy.Refresh = replacement.Task;
        var refresh = ((IAsyncRelayCommand)model.RefreshBillingCommand).ExecuteAsync(null);
        Assert.True(model.IsCheckingCloudAccess);
        Assert.True(model.IsBillingBusy);
        replacement.SetResult(ClientBillingSnapshot.LocalOpen() with
        {
            State = ClientBillingState.Active, IsCloudStatus = true, Message = "Current access"
        });
        await refresh;
        Assert.False(model.IsCheckingCloudAccess);
        Assert.False(model.IsBillingBusy);
        Assert.Equal(AiBillingPresentationMode.Metered, model.PresentationMode);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task LateCheckoutFeedbackDoesNotReachReplacementSession(bool sameAccount, bool fails)
    {
        var completion = new TaskCompletionSource<string>();
        var backend = Stub<IBackendSessionService>();
        var session = (Proxy)(object)backend;
        var billing = Stub<IClientBillingService>();
        ((Proxy)(object)billing).Checkout = completion.Task;
        var model = new AiAssistantViewModel(RegionApiFixture.Create(), Stub<IAiAssistantService>(),
            Stub<IAiToolExecutor>(), Stub<ILocalOpenAiCredentialService>(), new ConfigurationBuilder().Build(),
            billing, Stub<IBillingCheckoutReturnCoordinator>(), Stub<INavigationService>(),
            Stub<IAiWorkspaceContextProvider>(), Stub<IWorkspaceSelectionService>(),
            Stub<ITaskActivityRefreshNotifier>(), Stub<IClientAiConversationStore>(), backend);
        typeof(AiAssistantViewModel).GetProperty(nameof(model.ShowCreditPacks))!.SetValue(model, true);
        var pending = model.StartCreditCheckoutCommand.ExecuteAsync(new(null!, "credits", "Credits", "", "", "", "", false, true, 500, true));
        session.AccountId = sameAccount ? 7 : 99;
        session.Generation++;
        model.Status = "Current account feedback";
        var duplicate = model.StartCreditCheckoutCommand.ExecuteAsync(new(null!, "credits", "Credits", "", "", "", "", false, true, 500, true));
        Assert.True(duplicate.IsCompleted);
        Assert.Equal(1, ((Proxy)(object)billing).CheckoutCalls);
        Assert.True(model.IsBillingBusy);
        if (fails) completion.SetException(new HttpRequestException("Old transport failure"));
        else completion.SetResult("Old checkout opened");
        await pending;
        Assert.Equal("Current account feedback", model.Status);
        Assert.False(model.IsBillingBusy);
    }

    [Fact]
    public async Task CreditCheckoutCarriesOwnerCapturedBeforeBusyNotification()
    {
        var backend = Stub<IBackendSessionService>();
        var session = (Proxy)(object)backend;
        session.AccountId = 7;
        session.Generation = 41;
        var billing = Stub<IClientBillingService>();
        var billingProxy = (Proxy)(object)billing;
        billingProxy.Checkout = Task.FromResult("Opened");
        var model = new AiAssistantViewModel(RegionApiFixture.Create(), Stub<IAiAssistantService>(),
            Stub<IAiToolExecutor>(), Stub<ILocalOpenAiCredentialService>(), new ConfigurationBuilder().Build(),
            billing, Stub<IBillingCheckoutReturnCoordinator>(), Stub<INavigationService>(),
            Stub<IAiWorkspaceContextProvider>(), Stub<IWorkspaceSelectionService>(),
            Stub<ITaskActivityRefreshNotifier>(), Stub<IClientAiConversationStore>(), backend);
        typeof(AiAssistantViewModel).GetProperty(nameof(model.ShowCreditPacks))!.SetValue(model, true);
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(model.IsBillingBusy) || !model.IsBillingBusy) return;
            session.AccountId = 99;
            session.Generation = 42;
        };
        await model.StartCreditCheckoutCommand.ExecuteAsync(new(null!, "credits", "Credits", "", "", "", "", false, true, 500, true));
        Assert.Equal(new ClientBillingAccountContext(7, 41), billingProxy.CheckoutOwner);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CheckoutOwnerCancellationDoesNotReplaceCurrentFeedback(bool ownerChanged)
    {
        var completion = new TaskCompletionSource<string>();
        var billing = DispatchProxy.Create<IClientBillingService, Proxy>();
        ((Proxy)(object)billing).Checkout = completion.Task;
        var model = new AiAssistantViewModel(RegionApiFixture.Create(), Stub<IAiAssistantService>(),
            Stub<IAiToolExecutor>(), Stub<ILocalOpenAiCredentialService>(), new ConfigurationBuilder().Build(),
            billing, Stub<IBillingCheckoutReturnCoordinator>(), Stub<INavigationService>(),
            Stub<IAiWorkspaceContextProvider>(), Stub<IWorkspaceSelectionService>(),
            Stub<ITaskActivityRefreshNotifier>(), Stub<IClientAiConversationStore>(), Stub<IBackendSessionService>());
        typeof(AiAssistantViewModel).GetProperty(nameof(model.ShowCreditPacks))!.SetValue(model, true);
        var plan = new BillingPlanOption(new BillingPlanDto("credits", "Credits", null, "one_time", "USD", 499, null), "credits", "Credits", "", "", "", "", false, true, 500, true, null);
        var pending = ((IAsyncRelayCommand<BillingPlanOption>)model.StartCreditCheckoutCommand).ExecuteAsync(plan);
        model.Status = "Current account feedback";
        completion.SetException(ownerChanged
            ? new ClientBillingAccountChangedException("Old checkout owner changed")
            : new InvalidOperationException("Checkout unavailable"));
        await pending;
        Assert.False(model.IsBillingBusy);
        if (ownerChanged) Assert.Equal("Current account feedback", model.Status);
        else Assert.Contains("Checkout unavailable", model.Status);
    }

    [Theory]
    [InlineData("active", false)]
    [InlineData("locked", false)]
    [InlineData("unavailable", false)]
    [InlineData("error", false)]
    [InlineData("active", true)]
    [InlineData("locked", true)]
    [InlineData("unavailable", true)]
    [InlineData("error", true)]
    public async Task CloudAccessCheckKeepsPendingSeparateFromConfirmedResults(string outcome, bool refreshAgain)
    {
        var billing = Stub<IClientBillingService>();
        var proxy = (Proxy)(object)billing;
        proxy.Cloud = true;
        var completion = new TaskCompletionSource<ClientBillingSnapshot>();
        proxy.Refresh = completion.Task;
        var model = new AiAssistantViewModel(RegionApiFixture.Create(), Stub<IAiAssistantService>(),
            Stub<IAiToolExecutor>(), Stub<ILocalOpenAiCredentialService>(), new ConfigurationBuilder().Build(),
            billing, Stub<IBillingCheckoutReturnCoordinator>(), Stub<INavigationService>(),
            Stub<IAiWorkspaceContextProvider>(), Stub<IWorkspaceSelectionService>(),
            Stub<ITaskActivityRefreshNotifier>(), Stub<IClientAiConversationStore>(), Stub<IBackendSessionService>());
        var active = ClientBillingSnapshot.LocalOpen() with
        {
            State = ClientBillingState.Active, IsCloudStatus = true, Message = "Cloud AI ready"
        };
        var pending = Task.CompletedTask;
        if (refreshAgain)
        {
            completion.SetResult(active);
            Assert.False(model.IsCheckingCloudAccess);
            Assert.Equal(AiBillingPresentationMode.Metered, model.PresentationMode);
            completion = new TaskCompletionSource<ClientBillingSnapshot>();
            proxy.Refresh = completion.Task;
            pending = ((IAsyncRelayCommand)model.RefreshBillingCommand).ExecuteAsync(null);
        }

        Assert.True(model.IsCheckingCloudAccess);
        Assert.Equal("Checking cloud access…", model.AssistantStatusText);
        Assert.False(model.ShowAssistantUnavailableCard);
        Assert.False(model.ShowCloudHistoryPrivacyAction);
        if (refreshAgain) Assert.Equal(AiBillingPresentationMode.Metered, model.PresentationMode);

        if (outcome == "error") completion.SetException(new InvalidOperationException("Synthetic billing failure"));
        else completion.SetResult(active with
        {
            State = outcome switch
            {
                "active" => ClientBillingState.Active,
                "locked" => ClientBillingState.Required,
                _ => ClientBillingState.Unavailable
            }
        });
        await pending;
        Assert.False(model.IsCheckingCloudAccess);
        Assert.False(model.IsBillingBusy);
        Assert.Equal(model.Status, model.AssistantStatusText);
        Assert.Equal(outcome is "locked" or "unavailable" || outcome == "error" && !refreshAgain,
            model.ShowAssistantUnavailableCard);
        if (outcome == "active") Assert.Equal(AiBillingPresentationMode.Metered, model.PresentationMode);
    }

    private static T Stub<T>() where T : class => DispatchProxy.Create<T, Proxy>();
    public interface IPagedConversationStore : IClientAiConversationStore, IClientPagedAiConversationStore;
    public class Proxy : DispatchProxy
    {
        public Task<string>? Checkout { get; set; }
        public Task<ClientBillingSnapshot>? Refresh { get; set; }
        public Action? RefreshObserved { get; set; }
        public bool LastRefreshForced { get; private set; }
        public Task<BillingUsageQuoteResponseDto>? Quote { get; set; }
        public TaskCompletionSource QuoteStarted { get; } = new();
        public ClientBillingAccountContext? QuoteOwner { get; private set; }
        public int ConversationWrites { get; private set; }
        public bool Cloud { get; set; }
        public bool ServerSignIn { get; set; }
        public int AccountId { get; set; } = 7;
        public long Generation { get; set; }
        public ClientBillingAccountContext? CheckoutOwner { get; private set; }
        public int CheckoutCalls { get; private set; }
        public Task<IReadOnlyList<AiConversationSummaryDto>> History { get; set; } = Task.FromResult<IReadOnlyList<AiConversationSummaryDto>>([]);
        public Task Delete { get; set; } = Task.CompletedTask;
        public Task<ExecuteAiConversationActionResponseDto>? Execution { get; set; }
        public ClientBillingAccountContext? HistoryOwner { get; private set; }
        public WorkspaceDataMode? HistoryMode { get; private set; }
        public int HistoryCalls { get; private set; }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "RefreshCloudAsync")
            {
                LastRefreshForced = (bool)args![0]!;
                RefreshObserved?.Invoke();
                return Refresh;
            }
            if (method?.Name == "ListPageAsync")
            {
                HistoryOwner = (ClientBillingAccountContext?)args![2];
                HistoryMode = (WorkspaceDataMode?)args[3];
                HistoryCalls++;
                return ReadHistoryPageAsync(History);
            }
            if (method?.Name is "ListAsync" or "DeleteAsync" or "DeleteCloudHistoryAsync" or "ExecuteActionAsync")
            {
                HistoryOwner = args?.OfType<ClientBillingAccountContext>().LastOrDefault();
                HistoryMode = args?.LastOrDefault() as WorkspaceDataMode?;
                HistoryCalls++;
                return method.Name switch { "ListAsync" => History, "ExecuteActionAsync" => Execution, _ => Delete };
            }
            if (method?.Name == "CommitAccountState")
            {
                if ((int)args![0]! != AccountId || (long)args[1]! != Generation) throw new OperationCanceledException();
                ((Action)args[2]!)();
                return null;
            }
            if (method?.Name == "QuoteAiChatAsync")
            {
                QuoteOwner = args?.LastOrDefault() as ClientBillingAccountContext;
                QuoteStarted.TrySetResult();
                return Quote;
            }
            if (method?.Name is "CreateAsync" or "SendMessageAsync") ConversationWrites++;
            if (method?.Name == "StartCheckoutAsync") { CheckoutOwner = args?.LastOrDefault() as ClientBillingAccountContext; CheckoutCalls++; }
            return method?.Name switch
        {
            "StartCheckoutAsync" => Checkout,
            "GetRememberedUser" => new AuthUserDto { Id = AccountId },
            "get_AuthenticationGeneration" => Generation,
            "get_IsCloudMode" => Cloud,
            "get_UsesServerSignIn" => ServerSignIn,
            "RefreshCloudAsync" => Refresh,
            "InitializeAsync" => Task.CompletedTask,
            "BuildContextMessageAsync" => Task.FromResult(new ClientAiChatMessage("system", "Fixture workspace context")),
            _ => method?.ReturnType == typeof(bool) ? false : method?.ReturnType == typeof(long) ? 0L : null
        };
        }

        private static async Task<PageDto<AiConversationSummaryDto>> ReadHistoryPageAsync(
            Task<IReadOnlyList<AiConversationSummaryDto>> read)
        {
            var rows = await read;
            if (rows.Count > 50) throw new InvalidOperationException("This focused fixture requires one bounded page.");
            return new(rows, null, "fixture-v1", rows.Count);
        }
    }

    [Fact]
    public async Task UnmeteredServerSendsWithoutQuoteOrLocalKeyAndRendersReply()
    {
        var backend = Stub<IBackendSessionService>();
        ((Proxy)(object)backend).ServerSignIn = true;
        var billing = Stub<IClientBillingService>();
        var proxy = (Proxy)(object)billing;
        proxy.Cloud = true;
        proxy.Refresh = Task.FromResult(ClientBillingSnapshot.LocalOpen() with
        {
            State = ClientBillingState.CloudOpen, IsCloudStatus = true, HasAiAssistant = true,
            HasWorkspaceAccess = true, Usage = null, AiCredits = null
        });
        var conversations = DispatchProxy.Create<AiConversationLibraryPagingTests.IExchangeStore,
            AiConversationLibraryPagingTests.ExchangeStore>();
        var store = (AiConversationLibraryPagingTests.ExchangeStore)(object)conversations;
        var workspace = DispatchProxy.Create<IWorkspaceSelectionService, RemoteAiConversationPagingTests.State>();
        var model = new AiAssistantViewModel(RegionApiFixture.Create(), Stub<IAiAssistantService>(),
            Stub<IAiToolExecutor>(), Stub<ILocalOpenAiCredentialService>(), new ConfigurationBuilder().Build(),
            billing, Stub<IBillingCheckoutReturnCoordinator>(), Stub<INavigationService>(),
            Stub<IAiWorkspaceContextProvider>(), workspace, Stub<ITaskActivityRefreshNotifier>(), conversations, backend);
        await model.SelectConversationCommand.ExecuteAsync(model.Conversations[0]);
        model.Prompt = "hello";
        Assert.Equal(AiBillingPresentationMode.CloudOpen, model.PresentationMode);
        Assert.True(model.SendCommand.CanExecute(null));
        await ((IAsyncRelayCommand)model.SendCommand).ExecuteAsync(null);
        Assert.False(proxy.QuoteStarted.Task.IsCompleted);
        Assert.Equal(1, store.Sends);
        Assert.False(model.HasExchangeRecovery);
        Assert.Contains(model.Messages, m => m.Content == "Reply");
        Assert.False(model.ShowCreditWallet || model.ShowRemoteBilling || model.ShowNoAiCreditsWarning);
    }

    [Theory]
    [InlineData(ClientBillingState.CloudOpen, false, true)]
    [InlineData(ClientBillingState.CloudOpen, true, false)]
    [InlineData(ClientBillingState.Unavailable, false, true)]
    [InlineData(ClientBillingState.LocalOpen, true, false)]
    public void IndependentWalletRemainsHiddenUntilMetered(ClientBillingState state, bool ai, bool refreshAccess)
    {
        var backend = Stub<IBackendSessionService>();
        ((Proxy)(object)backend).ServerSignIn = true;
        var billing = Stub<IClientBillingService>();
        var proxy = (Proxy)(object)billing;
        proxy.Cloud = state != ClientBillingState.LocalOpen;
        proxy.Refresh = Task.FromResult(ClientBillingSnapshot.LocalOpen() with
        {
            State = state, IsCloudStatus = proxy.Cloud, HasAiAssistant = ai
        });
        var model = new AiAssistantViewModel(RegionApiFixture.Create(), Stub<IAiAssistantService>(),
            Stub<IAiToolExecutor>(), Stub<ILocalOpenAiCredentialService>(), new ConfigurationBuilder().Build(),
            billing, Stub<IBillingCheckoutReturnCoordinator>(), Stub<INavigationService>(),
            Stub<IAiWorkspaceContextProvider>(), Stub<IWorkspaceSelectionService>(),
            Stub<ITaskActivityRefreshNotifier>(), Stub<IClientAiConversationStore>(), backend);
        Assert.False(model.ShowRemoteBilling);
        Assert.Equal(refreshAccess, model.ShowRefreshAccess);
        Assert.False(model.ShowCreditWallet || model.ShowCreditPacks || model.ShowEstimateButton
            || model.ShowQuotePanel || model.ShowNoAiCreditsWarning);
        Assert.Equal("View account", model.AccountActionLabel);
    }
}
