using System.Reflection;
using KanbanTasker.AI.Abstractions;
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
    public async Task HistoryLoadsRecentPageAndPrependsOlderMessagesWithoutLosingDraft()
    {
        var store = DispatchProxy.Create<IHistoryStore, HistoryStore>();
        var state = (HistoryStore)(object)store;
        var model = Create(store);
        model.Prompt = "Keep this draft";

        await model.SelectConversationCommand.ExecuteAsync(model.Conversations[0]);
        Assert.Equal(new long?[] { 3, 4 }, model.Messages.Select(item => item.ConversationMessageId));
        Assert.Single(state.MessageRequests);
        var recent = model.Messages[0];
        var preservedScroll = 0;
        model.HistoryReconciliationStarting += () => preservedScroll++;
        await model.LoadOlderMessagesCommand.ExecuteAsync(null);
        Assert.Equal(new long?[] { 1, 2, 3, 4 }, model.Messages.Select(item => item.ConversationMessageId));
        Assert.Same(recent, model.Messages[2]);
        Assert.Equal("Keep this draft", model.Prompt);
        Assert.Equal("older", state.MessageRequests[1].Cursor);
        Assert.Equal(1, preservedScroll);
        Assert.Equal(0, state.LegacyDetails);
    }

    [Fact]
    public async Task CanceledHistoryCannotPublishLateOlderMessages()
    {
        var store = DispatchProxy.Create<IHistoryStore, HistoryStore>();
        var state = (HistoryStore)(object)store;
        var model = Create(store);
        await model.SelectConversationCommand.ExecuteAsync(model.Conversations[0]);
        var pending = new TaskCompletionSource<PageDto<AiConversationMessageDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        state.Older = pending.Task;
        var load = model.LoadOlderMessagesCommand.ExecuteAsync(null);
        model.CancelHistoryRead();
        pending.SetResult(new([Message(2), Message(1)], null, "v1"));
        await load;
        Assert.Equal(new long?[] { 3, 4 }, model.Messages.Select(item => item.ConversationMessageId));
        Assert.False(model.HasPagedHistory);
    }

    [Fact]
    public async Task ModelContextComesFromServerPolicyNotDisplayedMessagePages()
    {
        var store = DispatchProxy.Create<IHistoryStore, HistoryStore>();
        var workspace = DispatchProxy.Create<IWorkspaceSelectionService, RemoteAiConversationPagingTests.State>();
        var model = Create(store, workspace: workspace);
        await model.SelectConversationCommand.ExecuteAsync(model.Conversations[0]);
        var owner = typeof(AiAssistantViewModel).GetMethod("CaptureRequestOwner", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model, null);
        var read = (Task<IReadOnlyList<AiChatMessage>>)typeof(AiAssistantViewModel)
            .GetMethod("ReadQuoteHistoryAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(model, [new List<AiChatMessage> { new("user", "Only displayed latest page") }, CancellationToken.None, owner])!;

        var context = await read;
        Assert.Equal("Original first-80 policy context", Assert.Single(context).Content);
        Assert.DoesNotContain(context, item => item.Content.Contains("displayed", StringComparison.Ordinal));
    }

    public interface IHistoryStore : IPagedStore, IClientAiHistoryReader;

    public class HistoryStore : PageStore
    {
        public List<PageRequest> MessageRequests { get; } = [];
        public int LegacyDetails { get; private set; }
        public Task<PageDto<AiConversationMessageDto>> Older { get; set; } = Task.FromResult(
            new PageDto<AiConversationMessageDto>([Message(2), Message(1)], null, "v1"));

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "GetSummaryAsync") return Task.FromResult(new AiConversationSummaryDto { Id = 1, WorkspaceId = 3 });
            if (method?.Name == "GetMessagesPageAsync")
            {
                var page = (PageRequest)args![1]!;
                MessageRequests.Add(page);
                return page.Cursor is null
                    ? Task.FromResult(new PageDto<AiConversationMessageDto>([Message(4), Message(3)], "older", "v1", 4))
                    : Older;
            }
            if (method?.Name == "GetContextAsync") return Task.FromResult(new AiConversationContextDto(
                new() { Id = 1, WorkspaceId = 3 }, [new() { Role = "user", Content = "Original first-80 policy context" }], "first-80-created-at-id-v1"));
            if (method?.Name == "GetAsync") { LegacyDetails++; throw new InvalidOperationException("Do not read complete history."); }
            return base.Invoke(method, args);
        }
    }

    private static AiConversationMessageDto Message(long id) => new()
    {
        Id = id, ConversationId = 1, Content = $"Message {id}", Role = "user", CreatedAt = DateTimeOffset.UnixEpoch.AddMinutes(id)
    };
}
