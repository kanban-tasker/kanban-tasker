using System.Net;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class AiConversationLibraryPagingTests
{
    [Fact]
    public async Task ThousandContextBoardsRemainReachableWithOnePageAndPinnedSelection()
    {
        var provider = DispatchProxy.Create<IPagedContext, WindowContextSource>();
        var source = (WindowContextSource)(object)provider;
        var model = CreateContextModel(provider);
        model.SelectedContextKey = 8;
        model.Prompt = "Keep this unsent draft";
        var forward = new HashSet<int>();
        while (true)
        {
            forward.UnionWith(model.ContextPages.Items.Select(board => board.Id));
            Assert.InRange(model.ContextPages.Items.Count, 1, 50);
            Assert.InRange(model.ContextOptions.Count, 2, 52);
            Assert.Equal(1000, model.ContextPages.TotalCount);
            Assert.Equal(8, model.SelectedContextKey);
            Assert.Equal("Keep this unsent draft", model.Prompt);
            if (!model.LoadMoreContextsCommand.CanExecute(null)) break;
            await model.LoadMoreContextsCommand.ExecuteAsync(null);
        }
        Assert.Equal(1000, forward.Count);
        Assert.Equal(20, source.Reads.Count);
        await model.PreviousContextsCommand.ExecuteAsync(null);
        Assert.Equal(901, model.ContextPages.Items[0].Id);
        await model.LoadMoreContextsCommand.ExecuteAsync(null);
        Assert.Equal(950, model.ContextPages.Items[0].Id);
        Assert.Null(source.Reads[^1].Cursor);
        Assert.Equal(950, source.Reads[^1].Anchor);
        await model.LoadMoreContextsCommand.ExecuteAsync(null);
        Assert.Equal(1000, Assert.Single(model.ContextPages.Items).Id);
        var backward = new HashSet<int>();
        while (true)
        {
            backward.UnionWith(model.ContextPages.Items.Select(board => board.Id));
            Assert.InRange(model.ContextOptions.Count, 2, 52);
            if (!model.PreviousContextsCommand.CanExecute(null)) break;
            await model.PreviousContextsCommand.ExecuteAsync(null);
        }
        Assert.Contains(1, backward);
        Assert.Equal(1000, backward.Count);
        await model.RefreshContextsCommand.ExecuteAsync(null);
        Assert.Equal(1, model.ContextPages.Items[0].Id);
        Assert.False(model.ContextPages.HasPrevious);
        Assert.Equal(0, source.LegacyCalls);
        Assert.Empty(model.PendingActions);
        model.CancelContextReads();
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, false)]
    [InlineData(HttpStatusCode.Unauthorized, true)]
    [InlineData(HttpStatusCode.Forbidden, true)]
    public async Task ContextFailureRetainsOrWithdrawsOwnedSelectionAndCanReconnect(HttpStatusCode status, bool denied)
    {
        var provider = DispatchProxy.Create<IPagedContext, WindowContextSource>();
        var source = (WindowContextSource)(object)provider;
        var model = CreateContextModel(provider);
        model.SelectedContextKey = 8;
        model.Prompt = "Unsent";
        source.Failure = new KanbanApiException(status, "Private failure");
        await model.LoadMoreContextsCommand.ExecuteAsync(null);
        Assert.True(model.ContextPages.HasError);
        Assert.DoesNotContain("Private", model.ContextPages.Error);
        Assert.Equal(denied ? 0 : 50, model.ContextPages.Items.Count);
        Assert.Equal(denied ? 0 : 8, model.SelectedContextKey);
        Assert.Equal("Unsent", model.Prompt);
        await model.RefreshContextsCommand.ExecuteAsync(null);
        Assert.False(model.ContextPages.HasError);
        Assert.Equal(50, model.ContextPages.Items.Count);
        model.CancelContextReads();
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "paging_collection_changed")]
    [InlineData(HttpStatusCode.BadRequest, "paging_cursor_invalid")]
    public async Task ExpiredContinuationUsesOneReadOnlyBeginningRecovery(HttpStatusCode status, string code)
    {
        var provider = DispatchProxy.Create<IPagedContext, WindowContextSource>();
        var source = (WindowContextSource)(object)provider;
        var model = CreateContextModel(provider);
        source.Failure = new KanbanApiException(status, "Changed", code);
        await model.LoadMoreContextsCommand.ExecuteAsync(null);
        Assert.Equal(3, source.Reads.Count);
        Assert.Null(source.Reads[^1].Cursor);
        Assert.Null(source.Reads[^1].Anchor);
        Assert.Equal(1, model.ContextPages.Items[0].Id);
        Assert.False(model.ContextPages.HasError);
        Assert.Empty(model.PendingActions);
        model.CancelContextReads();
    }

    [Fact]
    public async Task ContextSearchAndRetiredAccountCannotPublishLatePages()
    {
        var provider = DispatchProxy.Create<IPagedContext, WindowContextSource>();
        var source = (WindowContextSource)(object)provider;
        var backend = Stub<IBackendSessionService>();
        var state = (AiAssistantCheckoutFeedbackTests.Proxy)(object)backend;
        var model = CreateContextModel(provider, backend);
        model.SelectedContextKey = 8;
        model.Prompt = "Draft";
        var held = new TaskCompletionSource<PageDto<BoardSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Held = held.Task;
        var old = model.LoadMoreContextsCommand.ExecuteAsync(null);
        model.ContextSearchText = "Board 1000";
        await model.RefreshContextsCommand.ExecuteAsync(null);
        held.SetResult(new([ContextSource.Row(777)], null, "v1", 1));
        await old;
        Assert.Equal(1000, Assert.Single(model.ContextPages.Items).Id);
        Assert.Equal([0, 8, 1000], model.ContextOptions.Select(option => option.SelectionKey));
        Assert.Equal("Draft", model.Prompt);
        model.ContextSearchText = "";
        await model.RefreshContextsCommand.ExecuteAsync(null);
        held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Held = held.Task;
        old = model.LoadMoreContextsCommand.ExecuteAsync(null);
        state.AccountId = 99;
        state.Generation++;
        held.SetResult(new([ContextSource.Row(777)], null, "v1", 1));
        await old;
        Assert.DoesNotContain(model.ContextOptions, choice => choice.BoardId == 777);
        model.CancelContextReads();
    }

    [Fact]
    public async Task ContextCooldownPreventsAutomaticOrImmediateReadRetries()
    {
        var provider = DispatchProxy.Create<IPagedContext, WindowContextSource>();
        var source = (WindowContextSource)(object)provider;
        var model = CreateContextModel(provider);
        source.Failure = new KanbanApiException(HttpStatusCode.TooManyRequests, "Slow down", retryAfter: TimeSpan.FromMilliseconds(100));
        var available = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.LoadMoreContextsCommand.CanExecuteChanged += (_, _) =>
        {
            if (model.LoadMoreContextsCommand.CanExecute(null)) available.TrySetResult();
        };
        await model.LoadMoreContextsCommand.ExecuteAsync(null);
        Assert.NotNull(model.ContextPages.RetryAt);
        Assert.False(model.LoadMoreContextsCommand.CanExecute(null));
        await model.LoadMoreContextsCommand.ExecuteAsync(null);
        Assert.Equal(2, source.Reads.Count);
        Assert.Equal(50, model.ContextPages.Items.Count);
        await available.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, source.Reads.Count);
        await model.LoadMoreContextsCommand.ExecuteAsync(null);
        Assert.Equal(3, source.Reads.Count);
        Assert.False(model.ContextPages.HasError);
        model.CancelContextReads();
    }

    public class WindowContextSource : ContextSource
    {
        public List<ClientBillingAccountContext> Accounts { get; } = [];
        public List<int> Workspaces { get; } = [];
        public List<(string Query, string? Cursor, int? Anchor, int? Before)> Reads { get; } = [];
        public Exception? Failure { get; set; }
        public Task<PageDto<BoardSummaryDto>>? Held { get; set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name != "ReadContextOptionsAsync") return base.Invoke(method, args);
            var query = (string)args![1]!;
            var page = (PageRequest)args[2]!;
            var anchor = (int?)args[5];
            var before = (int?)args[6];
            Workspaces.Add((int)args[0]!);
            Accounts.Add((ClientBillingAccountContext)args[3]!);
            BoardSummaryDto ScopedRow(int id) => Row(id) with { WorkspaceId = (int)args[0]!, Name = $"Board {id:D4}" };
            Assert.Equal(50, page.PageSize);
            Reads.Add((query, page.Cursor, anchor, before));
            if (Failure is { } failure)
            {
                Failure = null;
                return Task.FromException<PageDto<BoardSummaryDto>>(failure);
            }
            if (Held is { } held)
            {
                Held = null;
                return held;
            }
            if (query.Length > 0) return Task.FromResult(new PageDto<BoardSummaryDto>([ScopedRow(1000)], null, "v1", 1));
            var offset = before.HasValue ? Math.Max(0, before.Value - 1 - 50)
                : page.Cursor is not null ? int.Parse(page.Cursor) : anchor.GetValueOrDefault(1) - 1;
            var end = before.HasValue ? before.Value - 1 : Math.Min(1000, offset + 50);
            var rows = Enumerable.Range(offset + 1, end - offset)
                .Select(ScopedRow).ToArray();
            var next = before.HasValue ? offset == 0 ? null : offset.ToString()
                : end == 1000 ? null : end.ToString();
            return Task.FromResult(new PageDto<BoardSummaryDto>(rows, next, "v1", 1000,
                IsAnchoredWindow: anchor.HasValue || before.HasValue));
        }
    }

    [Fact]
    public async Task ContextNavigationRebindsAccountBeforeReadingWhenSessionEventIsDelayed()
    {
        var provider = DispatchProxy.Create<IPagedContext, WindowContextSource>();
        var source = (WindowContextSource)(object)provider;
        var backend = Stub<IBackendSessionService>();
        var state = (AiAssistantCheckoutFeedbackTests.Proxy)(object)backend;
        var model = CreateContextModel(provider, backend);
        model.SelectedContextKey = 8;
        model.Prompt = "Preserve the unsent draft";

        state.AccountId = 99;
        state.Generation++;
        await model.LoadMoreContextsCommand.ExecuteAsync(null);

        Assert.Equal(99, source.Accounts[^1].AccountId);
        Assert.Null(source.Reads[^1].Cursor);
        Assert.Null(source.Reads[^1].Anchor);
        Assert.Equal(1, model.ContextPages.Items[0].Id);
        Assert.Equal(0, model.SelectedContextKey);
        Assert.Equal("Preserve the unsent draft", model.Prompt);
        model.CancelContextReads();
    }

    [Fact]
    public async Task ContextWorkspaceReplacementWithdrawsOldSelectionAndLatePageWithoutLosingDraft()
    {
        var provider = DispatchProxy.Create<IPagedContext, WindowContextSource>();
        var source = (WindowContextSource)(object)provider;
        var workspace = DispatchProxy.Create<IWorkspaceSelectionService, ContextWorkspaceSource>();
        var workspaceState = (ContextWorkspaceSource)(object)workspace;
        var model = Create(Stub<IClientAiConversationStore>(), workspace: workspace, contextProvider: provider);
        model.SelectedContextKey = 8;
        model.Prompt = "Workspace-independent unsent draft";
        var held = new TaskCompletionSource<PageDto<BoardSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Held = held.Task;
        var old = model.LoadMoreContextsCommand.ExecuteAsync(null);
        workspaceState.WorkspaceId = 12;
        workspaceState.Changed?.Invoke(null, EventArgs.Empty);
        held.SetResult(new([ContextSource.Row(777)], null, "v1", 1));
        await old;
        Assert.Equal(12, source.Workspaces[^1]);
        Assert.Equal(0, model.SelectedContextKey);
        Assert.DoesNotContain(model.ContextOptions, choice => choice.BoardId == 777);
        Assert.Equal("Workspace-independent unsent draft", model.Prompt);
        model.IsBusy = true;
        var calls = source.Reads.Count;
        Assert.False(model.LoadMoreContextsCommand.CanExecute(null));
        Assert.False(model.PreviousContextsCommand.CanExecute(null));
        Assert.False(model.RefreshContextsCommand.CanExecute(null));
        await model.LoadMoreContextsCommand.ExecuteAsync(null);
        Assert.Equal(calls, source.Reads.Count);
        model.CancelContextReads();
    }

    [Fact]
    public void InitialInvalidCursorContractDoesNotAutomaticallyReplay()
    {
        var provider = DispatchProxy.Create<IPagedContext, WindowContextSource>();
        var source = (WindowContextSource)(object)provider;
        source.Failure = new KanbanApiException(HttpStatusCode.BadRequest, "Invalid", "paging_cursor_invalid");
        var model = CreateContextModel(provider);
        Assert.Single(source.Reads);
        Assert.True(model.ContextPages.HasError);
        Assert.Empty(model.ContextPages.Items);
        Assert.Empty(model.PendingActions);
        model.CancelContextReads();
    }

    public class ContextWorkspaceSource : BoardsDiscoveryPagingTests.Source
    {
        public int WorkspaceId { get; set; } = 11;
        public EventHandler? Changed { get; set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method?.Name)
            {
                case "get_CurrentWorkspaceId": return (int?)WorkspaceId;
                case "add_SelectedWorkspaceChanged": Changed += (EventHandler)args![0]!; return null;
                case "remove_SelectedWorkspaceChanged": Changed -= (EventHandler)args![0]!; return null;
                default: return base.Invoke(method, args);
            }
        }
    }
}
