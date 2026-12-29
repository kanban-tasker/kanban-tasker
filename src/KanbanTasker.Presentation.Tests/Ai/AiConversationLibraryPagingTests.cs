using System.Net;
using System.Reflection;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class AiConversationLibraryPagingTests
{
    [Fact]
    public async Task LibraryLoadsOnlyFirstPageThenExplicitNextPageWithOriginalOwner()
    {
        var store = DispatchProxy.Create<IPagedStore, PageStore>();
        var proxy = (PageStore)(object)store;
        var model = Create(store);
        Assert.Equal(1, Assert.Single(model.Conversations).Id);
        Assert.Single(proxy.Requests);
        Assert.Equal(new ClientBillingAccountContext(7, 0), proxy.Owners.Single());
        model.Prompt = "Keep this unsent draft";
        await model.LoadMoreConversationsCommand.ExecuteAsync(null);
        Assert.Equal([1L, 2L], model.Conversations.Select(item => item.Id));
        Assert.Equal("next", proxy.Requests[1].Cursor);
        Assert.True(model.ConversationPages.IsComplete);
        Assert.Equal("Keep this unsent draft", model.Prompt);
    }

    [Fact]
    public async Task FailedPageKeepsLibraryAndProvidesRetryWithoutLegacyRead()
    {
        var store = DispatchProxy.Create<IPagedStore, PageStore>();
        var proxy = (PageStore)(object)store;
        var model = Create(store);
        proxy.Next = Task.FromException<PageDto<AiConversationSummaryDto>>(
            new KanbanApiException(HttpStatusCode.ServiceUnavailable, "Private upstream error"));
        await model.LoadMoreConversationsCommand.ExecuteAsync(null);
        Assert.Single(model.Conversations);
        Assert.True(model.ConversationPages.HasError);
        Assert.DoesNotContain("Private", model.ConversationPages.Error);
        proxy.Next = Task.FromResult(new PageDto<AiConversationSummaryDto>([new() { Id = 2 }], null, "v1"));
        await model.LoadMoreConversationsCommand.ExecuteAsync(null);
        Assert.Equal(2, model.Conversations.Count);
        Assert.Equal(0, proxy.LegacyReads);
    }

    [Fact]
    public async Task NextPageAfterAccountSwitchStartsNewLibraryRatherThanReusingCursor()
    {
        var store = DispatchProxy.Create<IPagedStore, PageStore>();
        var proxy = (PageStore)(object)store;
        var backend = Stub<IBackendSessionService>();
        var state = (AiAssistantCheckoutFeedbackTests.Proxy)(object)backend;
        var model = Create(store, backend);
        state.AccountId = 99;
        state.Generation = 1;
        await model.LoadMoreConversationsCommand.ExecuteAsync(null);
        Assert.Null(proxy.Requests[1].Cursor);
        Assert.Equal(new ClientBillingAccountContext(99, 1), proxy.Owners[1]);
        Assert.Single(model.Conversations);
    }

    private static AiAssistantViewModel Create(IClientAiConversationStore store, IBackendSessionService? backend = null,
        IWorkspaceSelectionService? workspace = null, IAiWorkspaceContextProvider? contextProvider = null,
        IClientBillingService? billingService = null, KanbanApiClient? api = null,
        INavigationService? navigation = null, IApiAccessTokenProvider? tokens = null)
    {
        var billing = billingService ?? Stub<IClientBillingService>();
        ((AiAssistantCheckoutFeedbackTests.Proxy)(object)billing).Cloud = true;
        return new(api ?? RegionApiFixture.Create(), Stub<IAiAssistantService>(),
            Stub<IAiToolExecutor>(), Stub<ILocalOpenAiCredentialService>(), new ConfigurationBuilder().Build(),
            billing, Stub<IBillingCheckoutReturnCoordinator>(), navigation ?? Stub<INavigationService>(),
            contextProvider ?? Stub<IAiWorkspaceContextProvider>(), workspace ?? Stub<IWorkspaceSelectionService>(),
            Stub<ITaskActivityRefreshNotifier>(), store, backend ?? Stub<IBackendSessionService>(), navigationTokens: tokens);
    }

    private static T Stub<T>() where T : class => DispatchProxy.Create<T, AiAssistantCheckoutFeedbackTests.Proxy>();
    public interface IPagedStore : IClientAiConversationStore, IClientPagedAiConversationStore;

    public class PageStore : DispatchProxy
    {
        public List<PageRequest> Requests { get; } = [];
        public List<ClientBillingAccountContext?> Owners { get; } = [];
        public int LegacyReads { get; private set; }
        public Task<PageDto<AiConversationSummaryDto>> First { get; set; } =
            Task.FromResult(new PageDto<AiConversationSummaryDto>([new() { Id = 1 }], "next", "v1", 2));
        public Task<PageDto<AiConversationSummaryDto>> Next { get; set; } =
            Task.FromResult(new PageDto<AiConversationSummaryDto>([new() { Id = 2 }], null, "v1"));

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "ListPageAsync")
            {
                var page = (PageRequest)args![0]!;
                Requests.Add(page);
                Owners.Add((ClientBillingAccountContext?)args[2]);
                return page.Cursor is null
                    ? First
                    : Next;
            }
            if (method?.Name == "ListAsync") { LegacyReads++; throw new InvalidOperationException("Legacy must not be used."); }
            return method?.ReturnType == typeof(bool) ? false : null;
        }
    }
}
