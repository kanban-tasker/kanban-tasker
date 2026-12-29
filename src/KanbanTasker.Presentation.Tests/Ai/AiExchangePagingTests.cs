using System.Net;
using System.Reflection;
using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class AiConversationLibraryPagingTests
{
    [Theory]
    [InlineData(HttpStatusCode.Forbidden, AiAvailabilityDto.Unsupported, true)]
    [InlineData(HttpStatusCode.Forbidden, AiAvailabilityDto.Unverified, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, AiAvailabilityDto.Unavailable, true)]
    [InlineData(HttpStatusCode.BadGateway, AiAvailabilityDto.Unsupported, false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, AiAvailabilityDto.Unsupported, false)]
    [InlineData(HttpStatusCode.Forbidden, AiAvailabilityDto.Unavailable, false)]
    public async Task OnlyConfirmedRegionalRejectionClearsExchangeRecovery(
        HttpStatusCode status, string code, bool rejected)
    {
        var (model, state) = await CreateExchangeModel();
        state.SendResponse = Task.FromException<AiConversationExchangeResultDto>(
            new KanbanApiException(status, "Synthetic response", code));
        model.Prompt = "Preserve this request";

        await ((IAsyncRelayCommand)model.SendCommand).ExecuteAsync(null);

        Assert.Equal(!rejected, model.HasExchangeRecovery);
        Assert.Equal(1, state.Sends);
        Assert.Equal(0, state.StatusReads);
        if (rejected)
            Assert.Equal("Preserve this request", model.Prompt);
        else
            Assert.False(model.CanSendPrompt);
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(4, false, false)]
    [InlineData(9, false, false)]
    [InlineData(9, true, false)]
    [InlineData(9, true, true)]
    public async Task WalletDisplayHandsReservationToAuthoritativeUsageWithoutShowingOldBalance(int charged, bool firstReadFails, bool newerNotice)
    {
        var store = DispatchProxy.Create<IExchangeStore, ExchangeStore>();
        var billing = Stub<IClientBillingService>();
        var proxy = (AiAssistantCheckoutFeedbackTests.Proxy)(object)billing;
        var snapshot = ClientBillingSnapshot.LocalOpen() with
        {
            State = ClientBillingState.Active, IsCloudStatus = true,
            AiCredits = new(true, 100, 100, 0, 0, 0, 0, 0, 100, null)
        };
        proxy.Refresh = Task.FromResult(snapshot);
        proxy.Quote = Task.FromResult(new BillingUsageQuoteResponseDto("kanban", "7", "credits", "ai", 9, 100, true, 0, null));
        var model = Create(store, workspace: DispatchProxy.Create<IWorkspaceSelectionService, RemoteAiConversationPagingTests.State>(), billingService: billing);
        await model.SelectConversationCommand.ExecuteAsync(model.Conversations[0]);
        var refreshed = new TaskCompletionSource<ClientBillingSnapshot>();
        var reading = new TaskCompletionSource();
        proxy.Refresh = refreshed.Task;
        proxy.RefreshObserved = () => reading.TrySetResult();
        var frames = new List<(string Remaining, string Used, string Reserved)>();
        var tracking = false;
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(model.CreditsRemainingText)) return;
            tracking |= model.PendingReservedCredits > 0;
            if (tracking) frames.Add((model.CreditsRemainingText, model.CreditsUsedText, model.CreditsReservedText));
        };
        model.Prompt = "Hello";
        var send = ((IAsyncRelayCommand)model.SendCommand).ExecuteAsync(null);
        await reading.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(proxy.LastRefreshForced);
        Assert.Equal("91 credits remaining", model.CreditsRemainingText);
        Assert.Equal("Used 0", model.CreditsUsedText);
        Assert.Equal("Reserved 9", model.CreditsReservedText);
        Assert.True(model.HasPendingHold);
        Assert.Equal(0, model.PendingReservedCredits); // Display frame is not financial state.
        var accepted = snapshot with { AiCredits = snapshot.AiCredits! with
            { TotalRemaining = 100 - charged, MonthlyIncludedRemaining = 100 - charged, Used = charged } };
        if (firstReadFails) refreshed.SetException(new InvalidOperationException("Synthetic wallet refresh failure"));
        else refreshed.SetResult(accepted);
        await send;
        if (firstReadFails)
        {
            Assert.Equal("91 credits remaining", model.CreditsRemainingText);
            Assert.True(model.HasInteractionNotice);
            if (newerNotice) model.ShowInteractionNotice("Checkout opened");
            proxy.Refresh = Task.FromResult(accepted);
            await ((IAsyncRelayCommand)model.RefreshBillingCommand).ExecuteAsync(null);
            Assert.True(proxy.LastRefreshForced);
            Assert.Equal(newerNotice, model.HasInteractionNotice);
            if (newerNotice) Assert.Equal("Checkout opened", model.InteractionNotice);
        }
        var settled = ($"{100 - charged} credits remaining", $"Used {charged}", "Reserved 0");
        Assert.Equal(settled.Item1, model.CreditsRemainingText);
        Assert.False(model.HasPendingHold);
        Assert.NotEmpty(frames);
        Assert.All(frames, frame => Assert.True(frame == ("91 credits remaining", "Used 0", "Reserved 9") || frame == settled,
            $"Incoherent wallet frame: {frame}"));
        Assert.Equal(1, ((ExchangeStore)(object)store).Sends);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompletedReplyRefreshIsQuietAndRestoresCommandsButKeepsRealReadFailureRecovery(bool fails)
    {
        var (model, state) = await CreateExchangeModel();
        var read = new TaskCompletionSource<PageDto<AiConversationSummaryDto>>();
        state.AfterSendLibrary = read.Task;
        var retainedCount = model.ConversationWindowStatus;
        var newChatEnabled = model.NewChatCommand.CanExecute(null);
        model.NewChatCommand.CanExecuteChanged += (_, _) => newChatEnabled = model.NewChatCommand.CanExecute(null);
        var selected = model.SelectedConversation!;
        var selectEnabled = true;
        model.SelectConversationCommand.CanExecuteChanged += (_, _) => selectEnabled = model.SelectConversationCommand.CanExecute(selected);
        var refreshing = new TaskCompletionSource();
        model.ConversationPages.PropertyChanged += (_, _) =>
        {
            if (model.ConversationPages.IsLoading) refreshing.TrySetResult();
        };
        model.Prompt = "Hello";
        var pending = ((IAsyncRelayCommand)model.SendCommand).ExecuteAsync(null);
        await refreshing.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(model.ConversationPages.IsLoading);
        Assert.False(model.IsConversationPageLoading);
        Assert.False(model.ShowConversationHistoryRecovery);
        Assert.False(model.ShowMessageHistoryRecovery);
        Assert.NotEmpty(model.Conversations);
        Assert.Equal(retainedCount, model.ConversationWindowStatus);
        Assert.Contains(model.Messages, row => row.Content == "Reply");
        Assert.False(newChatEnabled);
        Assert.False(selectEnabled);

        if (fails) read.SetException(new InvalidOperationException("Synthetic history read failure"));
        else read.SetResult(new([new() { Id = 1, WorkspaceId = 3 }], null, "reconciled", 1));
        await pending;

        Assert.True(newChatEnabled);
        Assert.True(selectEnabled);
        Assert.Equal(fails, model.ShowConversationHistoryRecovery);
        Assert.False(model.ShowExchangeRecovery);
        Assert.Equal(1, state.Sends);
        Assert.Contains(model.Messages, row => row.Content == "Reply");
    }

    [Fact]
    public async Task CompletedExchangeMergesOnlyItsMessagesWithoutReadingEntireConversation()
    {
        var (model, state) = await CreateExchangeModel();
        model.Prompt = "Keep this unsent draft";
        var owner = typeof(AiAssistantViewModel).GetMethod("CaptureRequestOwner", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model, null);
        var sent = (Task<bool>)typeof(AiAssistantViewModel).GetMethod("TrySendIncrementalAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(model, [model.SelectedConversation!, "Hello", "request", model.SelectedContext.BoardId, new List<AiConversationContextMessageDto>(), CancellationToken.None, owner])!;
        Assert.True(await sent);
        Assert.Equal(1, state.Sends);
        Assert.Equal(0, state.LegacyDetails);
        Assert.Equal(new long?[] { 3, 4, 5, 6 }, model.Messages.Select(item => item.ConversationMessageId));
        Assert.False(model.HasExchangeRecovery);
        Assert.False(model.ConversationPages.NeedsRefresh);
        Assert.False(model.MessagePages.NeedsRefresh);
        Assert.True(model.LoadOlderMessagesCommand.CanExecute(null));
        Assert.Equal("Keep this unsent draft", model.Prompt);
    }

    [Fact]
    public async Task FirstSendPublishesChatAndReplyAndRestoresScrollPagingWithoutManualRefresh()
    {
        var store = DispatchProxy.Create<IExchangeStore, ExchangeStore>();
        var state = (ExchangeStore)(object)store;
        state.First = Task.FromResult(new PageDto<AiConversationSummaryDto>([], null, "empty", 0));
        var workspace = DispatchProxy.Create<IWorkspaceSelectionService, RemoteAiConversationPagingTests.State>();
        var model = Create(store, workspace: workspace);
        Assert.Empty(model.Conversations);
        model.Prompt = "Hello";

        await ((IAsyncRelayCommand)model.SendCommand).ExecuteAsync(null);

        Assert.Equal(1, state.Creates);
        Assert.Equal(1, state.Sends);
        Assert.Equal(1, Assert.Single(model.Conversations).Id);
        Assert.Contains(model.Messages, row => row.Content == "Reply");
        Assert.False(model.HasExchangeRecovery);
        Assert.False(model.ShowExchangeRecovery);
        Assert.False(model.ConversationPages.NeedsRefresh);
        Assert.False(model.MessagePages.NeedsRefresh);
        Assert.False(model.HasQuote);
        Assert.True(model.LoadOlderMessagesCommand.CanExecute(null));
        await model.LoadOlderMessagesCommand.ExecuteAsync(null);
        Assert.Contains(model.Messages, row => row.ConversationMessageId == 1);
        Assert.Equal(1, state.Sends);
        Assert.Equal(0, state.LegacyDetails);
    }

    [Fact]
    public async Task NormalPendingSendHasOnlyInConversationProgressButUncertainFailureRetainsRecovery()
    {
        var (model, state) = await CreateExchangeModel();
        var completion = new TaskCompletionSource<AiConversationExchangeResultDto>();
        state.SendResponse = completion.Task;
        model.Prompt = "Hello";
        var pending = ((IAsyncRelayCommand)model.SendCommand).ExecuteAsync(null);
        await state.SendStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(model.IsBusy);
        Assert.True(model.HasExchangeRecovery);
        Assert.False(model.ShowExchangeRecovery);
        Assert.True(model.IsAssistantThinking);
        completion.SetException(new TimeoutException("Synthetic transport timeout"));
        await pending;
        Assert.False(model.IsBusy);
        Assert.True(model.ShowExchangeRecovery);
        model.Prompt = "Don't resend";
        Assert.False(model.CanSendPrompt);
        Assert.Equal(1, state.Sends);
        Assert.Equal(0, state.StatusReads);
    }

    [Fact]
    public async Task ExplicitNewChatAppearsWithoutManualLibraryRefresh()
    {
        var (model, state) = await CreateExchangeModel();
        await ((IAsyncRelayCommand)model.NewChatCommand).ExecuteAsync(null);
        Assert.Equal(1, state.Creates);
        Assert.False(model.ConversationPages.NeedsRefresh);
        Assert.Equal(model.SelectedConversationId, Assert.Single(model.Conversations).Id);
        Assert.Equal(0, state.Sends);
    }

    [Fact]
    public async Task SavedCooldownBlocksNetworkChecksAndNewSends()
    {
        var (model, state) = await CreateExchangeModel();
        Recovery(model).Save(AiExchangeRecoveryStoreTests.Entry(1));
        await model.CheckExchangeCommand.ExecuteAsync(null);
        Assert.Equal(0, state.StatusReads);
        Assert.Contains("Wait", model.ExchangeRecoveryMessage);
        model.Prompt = "Do not duplicate";
        Assert.False(model.CanSendPrompt);
    }

    [Fact]
    public async Task CompletedRecoveryDoesNotAutomaticallyRepeatPendingTools()
    {
        var (model, state) = await CreateExchangeModel();
        var result = ExchangeResult();
        result.AssistantMessage.Actions.Add(new()
        {
            Id = 55, Status = "pending", Name = "create_task",
            Arguments = System.Text.Json.JsonSerializer.SerializeToElement(new { title = "Example" })
        });
        state.Status = Task.FromResult(new AiConversationExchangeStatusDto("completed", "", null, result));
        Recovery(model).Save(AiExchangeRecoveryStoreTests.Entry(1) with { ClientMessageId = "request", NextCheckAt = DateTimeOffset.MinValue });
        await model.CheckExchangeCommand.ExecuteAsync(null);
        Assert.Equal(0, state.ToolCalls);
        Assert.Single(model.PendingActions);
        Assert.False(model.HasExchangeRecovery);
        Assert.Equal(0, state.Sends);
    }

    [Theory]
    [InlineData("execution_unknown")]
    [InlineData("reconciliation_required")]
    public async Task UncertainTerminalStateLeavesExplicitAttentionWithoutResending(string status)
    {
        var (model, state) = await CreateExchangeModel();
        state.Status = Task.FromResult(new AiConversationExchangeStatusDto(status, status, null, null));
        Recovery(model).Save(AiExchangeRecoveryStoreTests.Entry(1) with { NextCheckAt = DateTimeOffset.MinValue });
        await model.CheckExchangeCommand.ExecuteAsync(null);
        Assert.Contains("will not repeat", model.ExchangeRecoveryMessage);
        Assert.True(Recovery(model).Find(7, 3, 1)!.Terminal);
        Assert.Equal(0, state.Sends);
    }

    [Fact]
    public async Task ProviderRetryAfterPersistsAcrossRecoveryAttempts()
    {
        var (model, state) = await CreateExchangeModel();
        state.Status = Task.FromException<AiConversationExchangeStatusDto>(new KanbanApiException(
            HttpStatusCode.TooManyRequests, "Slow down", retryAfter: TimeSpan.FromMinutes(4)));
        Recovery(model).Save(AiExchangeRecoveryStoreTests.Entry(1) with { NextCheckAt = DateTimeOffset.MinValue });
        await model.CheckExchangeCommand.ExecuteAsync(null);
        Assert.True(Recovery(model).Find(7, 3, 1)!.NextCheckAt > DateTimeOffset.UtcNow.AddMinutes(3));
        await model.CheckExchangeCommand.ExecuteAsync(null);
        Assert.Equal(1, state.StatusReads);
    }

    [Fact]
    public async Task LateRecoveryCannotPublishAfterAccountSwitch()
    {
        var backend = Stub<IBackendSessionService>();
        var session = (AiAssistantCheckoutFeedbackTests.Proxy)(object)backend;
        var (model, state) = await CreateExchangeModel(backend);
        var pending = new TaskCompletionSource<AiConversationExchangeStatusDto>();
        state.Status = pending.Task;
        Recovery(model).Save(AiExchangeRecoveryStoreTests.Entry(1) with { NextCheckAt = DateTimeOffset.MinValue });
        var check = model.CheckExchangeCommand.ExecuteAsync(null);
        session.AccountId = 99;
        session.Generation++;
        pending.SetResult(new("completed", "", null, ExchangeResult()));
        await check;
        Assert.DoesNotContain(model.Messages, message => message.ConversationMessageId == 6);
        Assert.False(model.HasExchangeRecovery);
        Assert.NotNull(Recovery(model).Find(7, 3, 1));
    }

    private static async Task<(AiAssistantViewModel, ExchangeStore)> CreateExchangeModel(IBackendSessionService? backend = null)
    {
        var store = DispatchProxy.Create<IExchangeStore, ExchangeStore>();
        var workspace = DispatchProxy.Create<IWorkspaceSelectionService, RemoteAiConversationPagingTests.State>();
        var model = Create(store, backend, workspace);
        await model.SelectConversationCommand.ExecuteAsync(model.Conversations[0]);
        return (model, (ExchangeStore)(object)store);
    }

    private static AiExchangeRecoveryStore Recovery(AiAssistantViewModel model) =>
        (AiExchangeRecoveryStore)typeof(AiAssistantViewModel).GetField("_exchangeRecovery", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(model)!;

    private static AiConversationExchangeResultDto ExchangeResult() => new(new() { Id = 1, WorkspaceId = 3 },
        new() { Id = 5, ConversationId = 1, ClientMessageId = "request", Role = "user", Content = "Hello" },
        new() { Id = 6, ConversationId = 1, Role = "assistant", Content = "Reply" });

    public interface IExchangeStore : IHistoryStore, IClientAiExchangeStore;

    public class ExchangeStore : HistoryStore
    {
        public int Sends { get; private set; }
        public int Creates { get; private set; }
        public Task<AiConversationExchangeResultDto>? SendResponse { get; set; }
        public Task<PageDto<AiConversationSummaryDto>>? AfterSendLibrary { get; set; }
        public TaskCompletionSource SendStarted { get; } = new();
        public int StatusReads { get; private set; }
        public int ToolCalls { get; private set; }
        public Task<AiConversationExchangeStatusDto> Status { get; set; } =
            Task.FromResult(new AiConversationExchangeStatusDto("processing", "", 30, null));

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "SupportsExchangesAsync") return Task.FromResult(true);
            if (method?.Name == "CreateAsync")
            {
                Creates++;
                var summary = new AiConversationDetailDto { Id = 1, WorkspaceId = 3, Title = "New chat" };
                First = Task.FromResult(new PageDto<AiConversationSummaryDto>([summary], null, "created", 1));
                return Task.FromResult(summary);
            }
            if (method?.Name == "SendExchangeAsync")
            {
                Sends++;
                SendStarted.TrySetResult();
                var result = ExchangeResult();
                result.UserMessage.ClientMessageId = ((SendAiConversationMessageRequestDto)args![1]!).ClientMessageId;
                First = AfterSendLibrary ?? Task.FromResult(new PageDto<AiConversationSummaryDto>([result.Conversation], null, "sent", 1));
                return SendResponse ?? Task.FromResult(result);
            }
            if (method?.Name == "GetExchangeStatusAsync") { StatusReads++; return Status; }
            if (method?.Name == "ExecuteActionAsync") { ToolCalls++; throw new InvalidOperationException("Recovery must not repeat tools."); }
            return base.Invoke(method, args);
        }
    }
}
