using System.Net;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class AiConversationLibraryPagingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitialLoadingIsDistinctFromEmptyAndLoadedHistory(bool empty)
    {
        var store = DispatchProxy.Create<IPagedStore, PageStore>();
        var proxy = (PageStore)(object)store;
        var pending = new TaskCompletionSource<PageDto<AiConversationSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        proxy.First = pending.Task;
        var model = Create(store);
        Assert.True(model.IsInitialConversationLoading);
        Assert.False(model.IsConversationPageLoading);
        Assert.False(model.HasNoConversations);
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var changed = new System.Collections.Concurrent.ConcurrentQueue<string?>();
        model.PropertyChanged += (_, args) =>
        {
            changed.Enqueue(args.PropertyName);
            if (args.PropertyName == nameof(model.IsConversationPageLoading) && !model.ConversationPages.IsLoading)
                settled.TrySetResult();
        };
        pending.SetResult(new(empty ? [] : [new() { Id = 1 }], null, "v1", empty ? 0 : 1));
        await settled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(model.IsInitialConversationLoading);
        Assert.False(model.IsConversationPageLoading);
        Assert.Equal(empty, model.HasNoConversations);
        Assert.False(model.ConversationPages.HasError);
        Assert.Contains(nameof(model.IsInitialConversationLoading), changed);
        Assert.Single(proxy.Requests);
    }

    [Fact]
    public async Task IncrementalLoadingKeepsRowsAndSelectionUntilItSettles()
    {
        var store = DispatchProxy.Create<IPagedStore, PageStore>();
        var proxy = (PageStore)(object)store;
        var model = Create(store);
        var first = Assert.Single(model.Conversations);
        var selected = model.SelectedConversation;
        model.Prompt = "Unsent draft";
        var pending = new TaskCompletionSource<PageDto<AiConversationSummaryDto>>();
        proxy.Next = pending.Task;
        var read = model.LoadMoreConversationsCommand.ExecuteAsync(null);
        Assert.False(model.IsInitialConversationLoading);
        Assert.True(model.IsConversationPageLoading);
        Assert.Same(first, Assert.Single(model.Conversations));
        Assert.Same(selected, model.SelectedConversation);
        pending.SetResult(new([new() { Id = 2 }], null, "v1"));
        await read;
        Assert.False(model.IsConversationPageLoading);
        Assert.Equal([1L, 2L], model.Conversations.Select(row => row.Id));
        Assert.Equal("Unsent draft", model.Prompt);
        Assert.Equal("next", proxy.Requests[1].Cursor);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ErrorStopsLoadingAndExistingRefreshRecovers(bool initial)
    {
        var store = DispatchProxy.Create<IPagedStore, PageStore>();
        var proxy = (PageStore)(object)store;
        var pending = new TaskCompletionSource<PageDto<AiConversationSummaryDto>>();
        if (initial) proxy.First = pending.Task;
        else proxy.Next = pending.Task;
        var model = Create(store);
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.IsConversationPageLoading) && !model.ConversationPages.IsLoading)
                failed.TrySetResult();
        };
        var read = initial ? Task.CompletedTask : model.LoadMoreConversationsCommand.ExecuteAsync(null);
        pending.SetException(new KanbanApiException(HttpStatusCode.ServiceUnavailable, "Private error"));
        await read;
        await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(model.IsInitialConversationLoading);
        Assert.False(model.IsConversationPageLoading);
        Assert.True(model.ConversationPages.HasError);
        Assert.True(model.ConversationPages.NeedsRefresh);
        Assert.False(model.HasNoConversations);
        Assert.Equal(initial ? 0 : 1, model.Conversations.Count);
        Assert.True(model.RefreshConversationsCommand.CanExecute(null));
        proxy.First = Task.FromResult(new PageDto<AiConversationSummaryDto>([new() { Id = 1 }], null, "v1", 1));
        await model.RefreshConversationsCommand.ExecuteAsync(null);
        Assert.False(model.ConversationPages.NeedsRefresh);
        Assert.Single(model.Conversations);
        Assert.Equal(0, proxy.LegacyReads);
    }
}
