using System.Net;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class AiConversationLibraryPagingTests
{
    [Fact]
    public async Task LocalContextFallbackShowsItsWarningBesideComposer()
    {
        var fixture = CreateContextRequestFixture();
        fixture.Billing.Cloud = false;
        fixture.Context.ContextFailure = new IOException("Synthetic local context read failure");
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var owner = typeof(AiAssistantViewModel).GetMethod("CaptureRequestOwner", flags)!.Invoke(fixture.Model, null);
        var read = (Task<IReadOnlyList<AiConversationContextMessageDto>>)typeof(AiAssistantViewModel)
            .GetMethod("BuildContextMessagesAsync", flags)!.Invoke(fixture.Model,
                [CancellationToken.None, owner, fixture.Model.SelectedContext])!;
        Assert.Empty(await read);
        Assert.True(fixture.Model.HasInteractionNotice);
        Assert.Contains("Sending without context", fixture.Model.InteractionNotice);
        fixture.Model.CancelContextReads();
    }

    [Fact]
    public async Task ContextSelectionDuringPreparationCannotChangeCreatedConversationOrExchangeScope()
    {
        var fixture = CreateContextRequestFixture();
        var context = new TaskCompletionSource<ClientAiChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Context.PendingContext = context.Task;
        fixture.Model.SelectedContextKey = 8;
        fixture.Model.Prompt = "Summarize the original board";
        var statuses = new List<string>();
        fixture.Model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(AiAssistantViewModel.Status)) statuses.Add(fixture.Model.Status);
        };

        var send = InvokeRequest(fixture.Model, "SendAsync");
        await fixture.Context.ContextStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        fixture.Model.SelectedContextKey = 0;
        context.SetResult(new("system", "Only board 8 context"));
        await send;

        Assert.Equal(8, fixture.Context.RequestedContext!.BoardId);
        Assert.Equal(8, fixture.Store.CreatedBoardId);
        Assert.True(fixture.Store.Request is not null, string.Join("; ", statuses));
        Assert.Equal(8, fixture.Store.Request!.BoardId);
        Assert.Equal("Only board 8 context", Assert.Single(fixture.Store.Request.ContextMessages!).Content);
        Assert.Equal(1, fixture.Store.Sends);
        fixture.Model.CancelContextReads();
    }

    [Theory]
    [InlineData(401, false)]
    [InlineData(403, false)]
    [InlineData(429, false)]
    [InlineData(503, false)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(-2, false)]
    [InlineData(401, true)]
    [InlineData(403, true)]
    [InlineData(429, true)]
    [InlineData(503, true)]
    [InlineData(0, true)]
    [InlineData(-1, true)]
    [InlineData(-2, true)]
    public async Task CloudContextFailureStopsBeforeQuoteCreationOrSendAndPreservesDraft(int status, bool estimate)
    {
        var fixture = CreateContextRequestFixture();
        fixture.Context.ContextFailure = status switch
        {
            0 => new InvalidOperationException("The server does not support the required context profile."),
            -1 => new InvalidDataException("The workspace context response is invalid."),
            -2 => new OperationCanceledException("The context owner changed."),
            _ => new KanbanApiException((HttpStatusCode)status, "Context unavailable. Try again.")
        };
        typeof(AiAssistantViewModel).GetProperty(nameof(AiAssistantViewModel.PresentationMode))!
            .SetValue(fixture.Model, AiBillingPresentationMode.Metered);
        fixture.Model.Prompt = "Keep this unsent draft";

        await InvokeRequest(fixture.Model, estimate ? "EstimateAsync" : "SendAsync");

        Assert.Equal("Keep this unsent draft", fixture.Model.Prompt);
        Assert.Empty(fixture.Model.Messages);
        Assert.Null(fixture.Billing.QuoteOwner);
        Assert.Equal(0, fixture.Store.Creates);
        Assert.Equal(0, fixture.Store.Sends);
        Assert.False(fixture.Model.IsBusy);
        Assert.DoesNotContain("Sending without context", fixture.Model.Status);
        fixture.Model.CancelContextReads();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkspaceChangeDuringContextCannotDispatchIntoReplacementWorkspace(bool changeBack)
    {
        var fixture = CreateContextRequestFixture();
        var context = new TaskCompletionSource<ClientAiChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Context.PendingContext = context.Task;
        fixture.Model.Prompt = "Original workspace request";
        var send = InvokeRequest(fixture.Model, "SendAsync");
        await fixture.Context.ContextStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        fixture.Workspace.ChangeWorkspace(99);
        if (changeBack) fixture.Workspace.ChangeWorkspace(3);
        context.SetResult(new("system", "Old private workspace context"));
        await send;

        Assert.Null(fixture.Billing.QuoteOwner);
        Assert.Equal(0, fixture.Store.Creates);
        Assert.Equal(0, fixture.Store.Sends);
        fixture.Model.CancelContextReads();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkspaceChangeDuringQuoteCannotPublishOrCreateConversation(bool estimate)
    {
        var fixture = CreateContextRequestFixture();
        var quote = new TaskCompletionSource<BillingUsageQuoteResponseDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Billing.Quote = quote.Task;
        typeof(AiAssistantViewModel).GetProperty(nameof(AiAssistantViewModel.PresentationMode))!
            .SetValue(fixture.Model, AiBillingPresentationMode.Metered);
        fixture.Model.Prompt = "Original workspace request";
        var send = InvokeRequest(fixture.Model, estimate ? "EstimateAsync" : "SendAsync");
        await fixture.Billing.QuoteStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        fixture.Workspace.ChangeWorkspace(99);
        fixture.Model.QuoteStatus = "Replacement workspace feedback";
        quote.SetResult(new("kanban", "ai", "credits", "fixture", 1, 10, true, 0, null));
        await send;

        Assert.False(fixture.Model.HasQuote);
        Assert.Equal("Replacement workspace feedback", fixture.Model.QuoteStatus);
        Assert.Equal(0, fixture.Store.Creates);
        Assert.Equal(0, fixture.Store.Sends);
        fixture.Model.CancelContextReads();
    }

    [Fact]
    public async Task DelayedAbsentExchangeCapabilityCannotBypassWorkspaceGenerationFence()
    {
        var fixture = CreateContextRequestFixture();
        var capability = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Store.Capability = capability.Task;
        fixture.Model.Prompt = "Do not send after leaving this workspace";
        var send = InvokeRequest(fixture.Model, "SendAsync");
        await fixture.Store.CapabilityStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        fixture.Workspace.ChangeWorkspace(99);
        fixture.Workspace.ChangeWorkspace(3);
        capability.SetResult(false);
        await send;

        Assert.Equal(0, fixture.Store.LegacySends);
        Assert.Equal(0, fixture.Store.Sends);
        fixture.Model.CancelContextReads();
    }

    private static Task InvokeRequest(AiAssistantViewModel model, string name) =>
        (Task)typeof(AiAssistantViewModel).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model, null)!;

    private static ContextRequestFixture CreateContextRequestFixture()
    {
        var provider = DispatchProxy.Create<IPagedContext, ContextSource>();
        var workspace = DispatchProxy.Create<IWorkspaceSelectionService, ContextWorkspace>();
        var store = DispatchProxy.Create<IExchangeStore, ContextExchangeStore>();
        var billing = Stub<IClientBillingService>();
        var billingState = (AiAssistantCheckoutFeedbackTests.Proxy)(object)billing;
        billingState.Refresh = Task.FromResult(ClientBillingSnapshot.LocalOpen());
        var model = Create(store, workspace: workspace, contextProvider: provider, billingService: billing);
        return new(model, (ContextSource)(object)provider, (ContextWorkspace)(object)workspace,
            (ContextExchangeStore)(object)store, billingState);
    }

    private sealed record ContextRequestFixture(AiAssistantViewModel Model, ContextSource Context,
        ContextWorkspace Workspace, ContextExchangeStore Store, AiAssistantCheckoutFeedbackTests.Proxy Billing);

    public class ContextWorkspace : DispatchProxy
    {
        private EventHandler? _changed;
        private int _workspaceId = 3;

        public void ChangeWorkspace(int id)
        {
            _workspaceId = id;
            _changed?.Invoke(this, EventArgs.Empty);
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "add_SelectedWorkspaceChanged") { _changed += (EventHandler)args![0]!; return null; }
            if (method?.Name == "remove_SelectedWorkspaceChanged") { _changed -= (EventHandler)args![0]!; return null; }
            return method?.Name switch
            {
                "get_CurrentWorkspaceId" => _workspaceId,
                "InitializeAsync" => Task.CompletedTask,
                _ => null
            };
        }
    }

    public class ContextExchangeStore : HistoryStore
    {
        public int Creates { get; private set; }
        public int? CreatedBoardId { get; private set; }
        public int Sends { get; private set; }
        public int LegacySends { get; private set; }
        public Task<bool> Capability { get; set; } = Task.FromResult(true);
        public TaskCompletionSource CapabilityStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public SendAiConversationMessageRequestDto? Request { get; private set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "SupportsExchangesAsync")
            {
                CapabilityStarted.TrySetResult();
                return Capability;
            }
            if (method?.Name == "SendMessageAsync")
            {
                LegacySends++;
                throw new InvalidOperationException("A stale request must never fall back to legacy send.");
            }
            if (method?.Name == "CreateAsync")
            {
                Creates++;
                CreatedBoardId = (int?)args![0];
                return Task.FromResult(new AiConversationDetailDto { Id = 1, WorkspaceId = 3, BoardId = CreatedBoardId });
            }
            if (method?.Name == "SendExchangeAsync")
            {
                Sends++;
                Request = (SendAiConversationMessageRequestDto)args![1]!;
                return Task.FromResult(new AiConversationExchangeResultDto(new() { Id = 1, WorkspaceId = 3 },
                    new() { Id = 5, ConversationId = 1, ClientMessageId = Request.ClientMessageId, Role = "user", Content = Request.Content },
                    new() { Id = 6, ConversationId = 1, Role = "assistant", Content = "Reply" }));
            }
            return base.Invoke(method, args);
        }
    }
}
