using System.Reflection;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class AiConversationLibraryPagingTests
{
    [Fact]
    public async Task ContextChoicesLoadIncrementallyWithoutChangingSelectionOrPrompt()
    {
        var provider = DispatchProxy.Create<IPagedContext, ContextSource>();
        var source = (ContextSource)(object)provider;
        var model = CreateContextModel(provider);
        Assert.Single(source.Queries);
        model.SelectedContextKey = 8;
        model.Prompt = "Unsaved prompt";
        await model.LoadMoreContextsCommand.ExecuteAsync(null);
        Assert.Equal([0, 8, 9], model.ContextOptions.Select(option => option.SelectionKey));
        Assert.Equal(8, model.SelectedContextKey);
        Assert.Equal("Unsaved prompt", model.Prompt);
        Assert.Equal(0, source.LegacyCalls);
        model.CancelContextReads();
    }

    [Fact]
    public async Task ContextSearchKeepsSelectedBoardOutsideFilteredPage()
    {
        var provider = DispatchProxy.Create<IPagedContext, ContextSource>();
        var source = (ContextSource)(object)provider;
        var model = CreateContextModel(provider);
        model.SelectedContextKey = 8;
        model.ContextSearchText = "off-page match";
        await model.RefreshContextsCommand.ExecuteAsync(null);
        Assert.Equal("off-page match", source.Queries.Last());
        Assert.Equal(8, model.SelectedContextKey);
        Assert.Contains(model.ContextOptions, option => option.BoardId == 88);
        model.CancelContextReads();
    }

    [Fact]
    public async Task ContextLatePageCannotCrossAccountBoundary()
    {
        var provider = DispatchProxy.Create<IPagedContext, ContextSource>();
        var source = (ContextSource)(object)provider;
        var backend = Stub<IBackendSessionService>();
        var state = (AiAssistantCheckoutFeedbackTests.Proxy)(object)backend;
        var model = CreateContextModel(provider, backend);
        var delayed = new TaskCompletionSource<PageDto<BoardSummaryDto>>();
        source.Next = delayed.Task;
        var load = model.LoadMoreContextsCommand.ExecuteAsync(null);
        state.AccountId = 99;
        state.Generation++;
        delayed.SetResult(new([ContextSource.Row(777)], null, "v1"));
        await load;
        Assert.DoesNotContain(model.ContextOptions, option => option.BoardId == 777);
        model.CancelContextReads();
    }

    [Fact]
    public async Task ContextCancelledOnViewExitCannotRepopulateChoices()
    {
        var provider = DispatchProxy.Create<IPagedContext, ContextSource>();
        var source = (ContextSource)(object)provider;
        var model = CreateContextModel(provider);
        var delayed = new TaskCompletionSource<PageDto<BoardSummaryDto>>();
        source.Next = delayed.Task;
        var load = model.LoadMoreContextsCommand.ExecuteAsync(null);
        model.CancelContextReads();
        delayed.SetResult(new([ContextSource.Row(777)], null, "v1"));
        await load;
        Assert.Single(model.ContextOptions);
        Assert.True(model.SelectedContext.IsAllBoards);
    }

    public interface IPagedContext : IAiWorkspaceContextProvider, IClientAiContextPageReader;

    [Fact]
    public async Task OversizedContextDoesNotSilentlyDispatchWithoutContext()
    {
        var provider = DispatchProxy.Create<IPagedContext, ContextSource>();
        var source = (ContextSource)(object)provider;
        source.ContextFailure = new AiWorkspaceContextScopeException();
        var model = CreateContextModel(provider);
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var owner = model.GetType().GetMethod("CaptureRequestOwner", flags)!.Invoke(model, null);
        var pending = (Task)model.GetType().GetMethod("BuildContextMessagesAsync", flags)!
            .Invoke(model, [CancellationToken.None, owner, model.SelectedContext])!;
        await Assert.ThrowsAsync<AiWorkspaceContextScopeException>(() => pending);
        Assert.DoesNotContain("Sending without context", model.Status);
        model.CancelContextReads();
    }

    [Fact]
    public async Task OversizedContextRestoresUnsentDraft()
    {
        var provider = DispatchProxy.Create<IPagedContext, ContextSource>();
        ((ContextSource)(object)provider).ContextFailure = new AiWorkspaceContextScopeException();
        var model = CreateContextModel(provider);
        model.Prompt = "Summarize my boards";
        var send = (Task)model.GetType().GetMethod("SendAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model, null)!;
        await send;
        Assert.Equal("Summarize my boards", model.Prompt);
        Assert.Contains("Select a specific board", model.Status);
        Assert.Empty(model.Messages);
        Assert.False(model.IsBusy);
        model.CancelContextReads();
    }

    private static KanbanTasker.Presentation.ViewModels.AiAssistantViewModel CreateContextModel(
        IAiWorkspaceContextProvider provider, IBackendSessionService? backend = null) =>
        Create(Stub<IClientAiConversationStore>(), backend,
            DispatchProxy.Create<IWorkspaceSelectionService, BoardsDiscoveryPagingTests.Source>(), provider);

    public class ContextSource : DispatchProxy
    {
        public List<string> Queries { get; } = [];
        public int LegacyCalls { get; private set; }
        public Exception? ContextFailure { get; set; }
        public TaskCompletionSource ContextStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ClientAiWorkspaceContextOption? RequestedContext { get; private set; }
        public Task<ClientAiChatMessage>? PendingContext { get; set; }
        public Task<PageDto<BoardSummaryDto>> Next { get; set; } = Task.FromResult(new PageDto<BoardSummaryDto>([Row(9)], null, "v1", 2));

        public static BoardSummaryDto Row(int id) => new(id, 1, $"Board {id}", "", DateTimeOffset.UtcNow, null, 0);

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "get_UsesCloudContextPaging") return true;
            if (method?.Name == "BuildContextMessageAsync")
            {
                RequestedContext = (ClientAiWorkspaceContextOption)args![0]!;
                ContextStarted.TrySetResult();
                if (PendingContext is not null) return PendingContext;
                return ContextFailure is null ? Task.FromResult(new ClientAiChatMessage("system", "context"))
                    : Task.FromException<ClientAiChatMessage>(ContextFailure);
            }
            if (method?.Name == "GetAvailableContextsAsync") { LegacyCalls++; throw new InvalidOperationException("No full catalog read."); }
            if (method?.Name == "ReadContextOptionsAsync")
            {
                var query = (string)args![1]!;
                Queries.Add(query);
                var page = (PageRequest)args[2]!;
                if (page.Cursor is not null) return Next;
                return Task.FromResult(new PageDto<BoardSummaryDto>([Row(query.Length == 0 ? 8 : 88)], query.Length == 0 ? "next" : null, "v1", query.Length == 0 ? 2 : 1));
            }
            return null;
        }
    }
}
