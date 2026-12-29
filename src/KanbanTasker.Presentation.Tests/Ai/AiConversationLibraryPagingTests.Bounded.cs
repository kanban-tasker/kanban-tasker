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
    public async Task RepeatedAcceptedSelectionRetainsOnlyWindowOwnersAndIndependentSelectedScalar()
    {
        var store = DispatchProxy.Create<IHistoryStore, BoundedHistoryStore>();
        var model = Create(store, workspace: DispatchProxy.Create<IWorkspaceSelectionService, RemoteAiConversationPagingTests.State>());
        model.Prompt = "Unsent draft stays raw";
        for (var index = 0; index < 200; index++)
            await model.SelectConversationCommand.ExecuteAsync(model.Conversations[index % model.Conversations.Count]);
        var owners = (System.Collections.IDictionary)typeof(AiAssistantViewModel)
            .GetField("_conversationOwners", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(model)!;
        Assert.Equal(model.Conversations.Count + 1, owners.Count);
        Assert.True(owners.Contains(model.SelectedConversation!));
        Assert.Equal(50, model.Conversations.Count);
        Assert.Equal(50, model.Messages.Count);
        Assert.Equal("Unsent draft stays raw", model.Prompt);
    }

    [Fact]
    public async Task ActualLibraryAndTranscriptTraverseThousandLongIdsInBothDirectionsWithoutDrainingOrLosingSelection()
    {
        var store = DispatchProxy.Create<IHistoryStore, BoundedHistoryStore>();
        var state = (BoundedHistoryStore)(object)store;
        var model = Create(store, workspace: DispatchProxy.Create<IWorkspaceSelectionService, RemoteAiConversationPagingTests.State>());
        var selected = model.Conversations[0];
        model.Prompt = "Keep the raw unsent draft";
        await model.SelectConversationCommand.ExecuteAsync(selected);
        selected = model.SelectedConversation!;
        Assert.Equal(1, state.LibraryReads);
        Assert.Equal(1, state.MessageReads);

        for (var page = 0; page < 19; page++)
        {
            await model.LoadMoreConversationsCommand.ExecuteAsync(null);
            await model.LoadOlderMessagesCommand.ExecuteAsync(null);
            Assert.InRange(model.Conversations.Count, 1, 300);
            Assert.InRange(model.Messages.Count, 1, 300);
        }

        Assert.Equal(1000, model.ConversationPages.TotalCount);
        Assert.Equal(1000, model.MessagePages.TotalCount);
        Assert.DoesNotContain(model.Conversations, row => row.Id == selected.Id);
        Assert.Same(selected, model.SelectedConversation);
        Assert.Equal("Keep the raw unsent draft", model.Prompt);
        Assert.Equal(BoundedHistoryStore.BaseId + 1, model.Messages[0].ConversationMessageId);
        Assert.Equal(BoundedHistoryStore.BaseId + 300, model.Messages[^1].ConversationMessageId);

        await model.LoadPreviousConversationsCommand.ExecuteAsync(null);
        await model.LoadNewerMessagesCommand.ExecuteAsync(null);
        Assert.Equal(BoundedHistoryStore.BaseId + 350, model.Conversations[0].Id);
        Assert.Equal(BoundedHistoryStore.BaseId + 51, model.Messages[0].ConversationMessageId);
        Assert.Equal(BoundedHistoryStore.BaseId + 350, model.Messages[^1].ConversationMessageId);
        Assert.Equal(0, state.LegacyReads);
        Assert.Equal(0, state.LegacyDetails);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SameOwnerDenialRetiresBothCountsAndFencesHeldSiblingSuccessUntilExplicitRecovery(bool denyLibrary)
    {
        var store = DispatchProxy.Create<IHistoryStore, BoundedHistoryStore>();
        var state = (BoundedHistoryStore)(object)store;
        var model = Create(store, workspace: DispatchProxy.Create<IWorkspaceSelectionService, RemoteAiConversationPagingTests.State>());
        await model.SelectConversationCommand.ExecuteAsync(model.Conversations[0]);
        model.Prompt = "Independent draft remains";
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        state.HoldLibrary = !denyLibrary ? held.Task : null;
        state.HoldMessages = denyLibrary ? held.Task : null;
        var sibling = denyLibrary ? model.LoadOlderMessagesCommand.ExecuteAsync(null)
            : model.LoadMoreConversationsCommand.ExecuteAsync(null);
        try
        {
            state.LibraryError = denyLibrary ? Denial() : null;
            state.MessageError = !denyLibrary ? Denial() : null;
            if (denyLibrary) await model.LoadMoreConversationsCommand.ExecuteAsync(null);
            else await model.LoadOlderMessagesCommand.ExecuteAsync(null);
            Assert.True(model.ConversationPages.IsAccessDenied);
            Assert.True(model.MessagePages.IsAccessDenied);
            Assert.Null(model.ConversationPages.TotalCount);
            Assert.Null(model.MessagePages.TotalCount);
            Assert.Empty(model.Conversations);
            Assert.Empty(model.Messages);
        }
        finally
        {
            held.TrySetResult();
            await sibling.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.Empty(model.Conversations);
        Assert.Empty(model.Messages);
        Assert.Equal("Independent draft remains", model.Prompt);
        state.HoldLibrary = state.HoldMessages = null;
        state.LibraryError = state.MessageError = null;
        await model.RefreshConversationsCommand.ExecuteAsync(null);
        Assert.Equal(50, model.Conversations.Count);
        Assert.Equal(1000, model.ConversationPages.TotalCount);
        Assert.Null(model.SelectedConversation);
    }

    [Fact]
    public async Task KnownExchangePairSurvivesFailedReadWithoutRepeatingSendOrCompleteHistory()
    {
        var store = DispatchProxy.Create<IBoundedExchangeStore, BoundedHistoryStore>();
        var state = (BoundedHistoryStore)(object)store;
        var model = Create(store, workspace: DispatchProxy.Create<IWorkspaceSelectionService, RemoteAiConversationPagingTests.State>());
        await model.SelectConversationCommand.ExecuteAsync(model.Conversations[0]);
        var owner = typeof(AiAssistantViewModel).GetMethod("CaptureRequestOwner", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model, null);
        state.MessageError = new KanbanApiException(HttpStatusCode.ServiceUnavailable, "Fixture unavailable");
        var sent = (Task<bool>)typeof(AiAssistantViewModel).GetMethod("TrySendIncrementalAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(model, [model.SelectedConversation!, "Hello", "request", model.SelectedContext.BoardId,
                new List<AiConversationContextMessageDto>(), CancellationToken.None, owner])!;
        Assert.True(await sent);
        Assert.Null(model.MessagePages.TotalCount);
        Assert.True(model.MessagePages.NeedsRefresh);
        Assert.NotNull(model.ConversationPages.TotalCount);
        Assert.False(model.ConversationPages.NeedsRefresh);
        Assert.True(model.MessagePages.HasError);
        Assert.Contains(model.Messages, row => row.ConversationMessageId == BoundedHistoryStore.BaseId + 1001);
        Assert.Contains(model.Messages, row => row.ConversationMessageId == BoundedHistoryStore.BaseId + 1002);
        Assert.Equal(1, state.Sends);
        Assert.Equal(0, state.LegacyDetails);
        Assert.False(model.HasExchangeRecovery);
    }

    private static KanbanApiException Denial() => new(HttpStatusCode.Forbidden, "Fixture denied");
    public interface IBoundedExchangeStore : IHistoryStore, IClientAiExchangeStore;

    public class BoundedHistoryStore : HistoryStore
    {
        public const long BaseId = 5_000_000_000;
        public int LibraryReads { get; private set; }
        public int MessageReads { get; private set; }
        public int Sends { get; private set; }
        public Exception? LibraryError { get; set; }
        public Exception? MessageError { get; set; }
        public Task? HoldLibrary { get; set; }
        public Task? HoldMessages { get; set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "SupportsExchangesAsync") return Task.FromResult(true);
            if (method?.Name == "SendExchangeAsync")
            {
                Sends++;
                var conversation = new AiConversationSummaryDto { Id = (long)args![0]!, WorkspaceId = 3 };
                return Task.FromResult(new AiConversationExchangeResultDto(conversation,
                    new() { Id = BaseId + 1001, ConversationId = conversation.Id,
                        ClientMessageId = ((SendAiConversationMessageRequestDto)args[1]!).ClientMessageId, Role = "user", Content = "Hello" },
                    new() { Id = BaseId + 1002, ConversationId = conversation.Id, Role = "assistant", Content = "Reply" }));
            }
            if (method?.Name == "ListPageAsync")
            {
                LibraryReads++;
                var read = (PageRequest)args![0]!;
                return ReadAsync(Page(read, (long?)args[4], (long?)args[5], id =>
                    new AiConversationSummaryDto { Id = id, WorkspaceId = 3 }), HoldLibrary, LibraryError);
            }
            if (method?.Name == "GetMessagesPageAsync")
            {
                MessageReads++;
                var parent = (long)args![0]!;
                return ReadAsync(Page((PageRequest)args[1]!, (long?)args[4], (long?)args[5], id =>
                    new AiConversationMessageDto { Id = id, ConversationId = parent, Role = "user", Content = $"Message {id}" }),
                    HoldMessages, MessageError);
            }
            if (method?.Name == "GetSummaryAsync")
                return Task.FromResult(new AiConversationSummaryDto { Id = (long)args![0]!, WorkspaceId = 3 });
            return base.Invoke(method, args);
        }

        private static async Task<PageDto<T>> ReadAsync<T>(PageDto<T> page, Task? hold, Exception? error)
        {
            if (hold is not null) await hold.WaitAsync(TimeSpan.FromSeconds(5));
            if (error is not null) throw error;
            return page;
        }

        private static PageDto<T> Page<T>(PageRequest read, long? anchor, long? before, Func<long, T> row)
        {
            var ids = Enumerable.Range(1, 1000).Reverse().Select(id => BaseId + id).ToArray();
            var start = anchor is { } first ? Array.IndexOf(ids, first) : 0;
            var end = ids.Length;
            if (before is { } last)
            {
                end = Array.IndexOf(ids, last);
                start = Math.Max(0, end - 50);
            }
            if (read.Cursor is not null) start = int.Parse(read.Cursor, System.Globalization.CultureInfo.InvariantCulture);
            var items = ids.Skip(start).Take(Math.Min(50, end - start)).Select(row).ToArray();
            var next = start + items.Length < end ? (start + items.Length).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
            return new(items, next, "v1", read.Cursor is null ? 1000 : null,
                IsAnchoredWindow: anchor.HasValue || before.HasValue);
        }
    }
}
