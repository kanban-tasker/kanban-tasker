using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.DataMode;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteListItemPagingTests
{
    [Theory]
    [InlineData("save")]
    [InlineData("toggle")]
    [InlineData("archive-item")]
    [InlineData("archive-list")]
    public async Task MutationsPinCapturedAccountAndWorkspace(string operation)
    {
        var calls = 0;
        using var transport = new Handler(request =>
        {
            calls++;
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            Assert.StartsWith("/api/v1/workspaces/11/lists/9", request.RequestUri!.AbsolutePath);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new TaskListItemDto { Id = 17, ListId = 9 }) };
        });
        var client = Create(transport);
        switch (operation)
        {
            case "save": await client.SaveItemAsync(11, 9, new() { Id = 17, ListId = 9 }, new(7, 1), default); break;
            case "toggle": await client.ToggleItemAsync(11, 9, 17, true, new(7, 1), default); break;
            case "archive-item": await client.ArchiveItemAsync(11, 9, 17, new(7, 1), default); break;
            case "archive-list": await client.ArchiveListAsync(11, 9, new(7, 1), default); break;
        }
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(0, 9)]
    [InlineData(18, 9)]
    [InlineData(17, 10)]
    public async Task SaveRejectsMismatchedAcknowledgmentWithoutReplaying(int id, int listId)
    {
        var calls = 0;
        using var transport = new Handler(_ =>
        {
            calls++;
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new TaskListItemDto { Id = id, ListId = listId }) };
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(transport).SaveItemAsync(
            11, 9, new() { Id = 17, ListId = 9 }, new(7, 1), default));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ItemAnchorRequiresCapabilityAndMatchingWindow(bool supported, bool anchored)
    {
        var reads = 0;
        using var transport = new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new PagingCapabilitiesDto(1, 50, 100,
                    supported ? ["list-items", "list-item-anchors"] : ["list-items"])) };
            reads++;
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            Assert.Contains("anchorItemId=80", request.RequestUri.Query);
            Assert.Contains("cursor=next", request.RequestUri.Query);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(
                new PageDto<TaskListItemDto>([], null, "v1", 90) { IsAnchoredWindow = anchored }) };
        });
        var read = () => Create(transport).ReadAsync(11, 9, new(), new() { Cursor = "next" }, new(7, 1), default, 80);
        if (supported && anchored) Assert.True((await read()).IsAnchoredWindow);
        else await Assert.ThrowsAsync<InvalidOperationException>(read);
        Assert.Equal(supported ? 1 : 0, reads);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ListAnchorRequiresCapabilityAndMatchingWindow(bool supported, bool anchored)
    {
        var reads = 0;
        using var transport = new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new PagingCapabilitiesDto(1, 50, 100,
                    supported ? ["lists", "list-anchors"] : ["lists"])) };
            reads++;
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            Assert.Contains("anchorListId=80", request.RequestUri.Query);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(
                new PageDto<TaskListSummaryDto>([], null, "v1", 80) { IsAnchoredWindow = anchored }) };
        });
        var read = () => Create(transport).ReadCatalogAsync(11, new(), new(), new(7, 1), default, 80);
        if (supported && anchored) Assert.True((await read()).IsAnchoredWindow);
        else await Assert.ThrowsAsync<InvalidOperationException>(read);
        Assert.Equal(supported ? 1 : 0, reads);
    }
    [Fact]
    public async Task ListItemsSendFullSearchScopeWithPinnedIdentity()
    {
        var requests = 0;
        using var handler = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (++requests == 1) return new(HttpStatusCode.OK) { Content = JsonContent.Create(new PagingCapabilitiesDto(1, 50, 100, ["list-items"])) };
            Assert.EndsWith("/lists/9/items", request.RequestUri!.AbsolutePath);
            Assert.Contains("query=Beyond%20first", request.RequestUri.Query);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new PageDto<TaskListItemDto>([new() { Id = 9, ListId = 9, Notes = new string('n', 3000) }], "next", "v1", 90)) };
        });
        var page = await Create(handler).ReadAsync(11, 9, new() { Query = "Beyond first" }, new(), new(7, 1), default);
        Assert.Equal(90, page.TotalCount);
        Assert.Equal(3000, Assert.Single(page.Items).Notes.Length);
        Assert.Equal(2, requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task AccessOrDependencyFailureCannotFallback(HttpStatusCode status)
    {
        var requests = 0;
        using var handler = new Handler(_ => { requests++; return new(status); });
        await Assert.ThrowsAsync<KanbanApiException>(() => Create(handler).ReadAsync(11, 9, new(), new(), new(7, 1), default));
        Assert.Equal(1, requests);
    }

    private static RemoteListItemPageReader Create(HttpMessageHandler handler) => new(
        new KanbanApiClient(new HttpClient(new AuthHeaderHandler(new Tokens("ambient-token")) { InnerHandler = handler }) { BaseAddress = new("https://paging.test/") }),
        DispatchProxy.Create<IWorkspaceContext, BoardsDiscoveryPagingTests.Source>(),
        DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>(), new Tokens("owner-token"),
        DispatchProxy.Create<IWorkspaceDataModeService, BoardsDiscoveryPagingTests.Source>());

    [Fact]
    public async Task CatalogReadsUseScopedPagesAndCompleteMetadataWithPinnedIdentity()
    {
        var calls = 0;
        using var handler = new Handler(request =>
        {
            calls++;
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("capabilities"))
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new PagingCapabilitiesDto(1, 50, 100, ["lists"])) };
            if (path.EndsWith("/lists"))
            {
                Assert.Contains("query=Other%20list", request.RequestUri.Query);
                Assert.Contains("archive=active", request.RequestUri.Query);
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new PageDto<TaskListSummaryDto>([], null, "v1", 0)) };
            }
            Assert.EndsWith("/workspaces/11/lists/9/metadata", path);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(
                new TaskListMetadataDto(9, 11, "List", new string('n', 4000), "#0C66E4", "List", 4, DateTimeOffset.UtcNow, null, null)) };
        });
        var reader = Create(handler);
        Assert.True(await reader.SupportsCatalogAsync(11, new(7, 1), default));
        await reader.ReadCatalogAsync(11, new() { Query = "Other list", Archive = "active" }, new(), new(7, 1), default);
        var detail = await reader.ReadMetadataAsync(11, 9, new(7, 1), default);
        Assert.Equal(4000, detail.Notes.Length);
        Assert.Equal(3, calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    public async Task MissingCapabilityCannotAuthorizeCloudCatalogFallback(HttpStatusCode status)
    {
        using var handler = new Handler(_ => new(status));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(handler).SupportsCatalogAsync(11, new(7, 1), default));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task CatalogErrorsCannotAllowLegacyFallback(HttpStatusCode status)
    {
        using var handler = new Handler(_ => new(status));
        await Assert.ThrowsAsync<KanbanApiException>(() => Create(handler).SupportsCatalogAsync(11, new(7, 1), default));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreatingListRequiresServerAppendAndNeverMutatesTheDraft(bool modern)
    {
        var requests = 0;
        using var handler = new AsyncHandler(async request =>
        {
            requests++;
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return modern
                    ? new(HttpStatusCode.OK) { Content = JsonContent.Create(new PagingCapabilitiesDto(1, 50, 100, ["list-append"])) }
                    : new(HttpStatusCode.NotFound);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.EndsWith("/workspaces/11/lists", request.RequestUri.AbsolutePath);
            var draft = await request.Content!.ReadFromJsonAsync<TaskListDto>();
            Assert.NotNull(draft);
            Assert.True(draft.AppendToEnd);
            Assert.Equal(0, draft.SortOrder);
            Assert.Equal(new string('n', 4000), draft.Notes);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new TaskListDto { Id = 9, WorkspaceId = 11, SortOrder = 101 }) };
        });
        var original = new TaskListDto { Name = "New list", Notes = new string('n', 4000), SortOrder = 42 };
        if (!modern)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => Create(handler).SaveListAsync(11, original, new(7, 1), default));
            Assert.Equal(1, requests);
            Assert.Equal(42, original.SortOrder);
            Assert.False(original.AppendToEnd);
            return;
        }
        var result = await Create(handler).SaveListAsync(11, original, new(7, 1), default);
        Assert.Equal(101, result.SortOrder);
        Assert.Equal(42, original.SortOrder);
        Assert.False(original.AppendToEnd);
        Assert.Equal(2, requests);
    }

    [Fact]
    public async Task PresentBackendWithoutAppendSupportDoesNotDispatchCreate()
    {
        var requests = 0;
        using var handler = new Handler(_ =>
        {
            requests++;
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new PagingCapabilitiesDto(1, 50, 100, ["lists"])) };
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(handler).SaveListAsync(11, new(), new(7, 1), default));
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task EditingListUsesCompletePinnedDraftWithoutCreateOnlyAppendFlag()
    {
        using var handler = new AsyncHandler(async request =>
        {
            Assert.Equal(HttpMethod.Patch, request.Method);
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            var draft = await request.Content!.ReadFromJsonAsync<TaskListDto>();
            Assert.NotNull(draft);
            Assert.Equal(9, draft.Id);
            Assert.Equal(42, draft.SortOrder);
            Assert.False(draft.AppendToEnd);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(draft) };
        });
        await Create(handler).SaveListAsync(11, new() { Id = 9, SortOrder = 42, AppendToEnd = true }, new(7, 1), default);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task CreateCapabilityFailureCannotFallBackOrDispatchSave(HttpStatusCode status)
    {
        var requests = 0;
        using var handler = new Handler(_ => { requests++; return new(status); });
        await Assert.ThrowsAsync<KanbanApiException>(() => Create(handler).SaveListAsync(11, new(), new(7, 1), default));
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task MismatchedSavedListCannotReplaceOwnedEditor()
    {
        using var handler = new Handler(_ => new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new TaskListDto { Id = 10, WorkspaceId = 12 })
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(handler).SaveListAsync(11, new() { Id = 9 }, new(7, 1), default));
    }

    [Fact]
    public async Task StepMoveDispatchesDirectionAndRevisionWithoutEnumeratingItems()
    {
        var requests = 0;
        using var handler = new AsyncHandler(async request =>
        {
            requests++;
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new PagingCapabilitiesDto(1, 50, 100, ["list-item-step"])) };
            Assert.EndsWith("/workspaces/11/lists/9/items/44/position", request.RequestUri.AbsolutePath);
            var move = await request.Content!.ReadFromJsonAsync<MoveListItemRequestDto>();
            Assert.Equal(1, move!.Direction);
            Assert.Equal("39", move.CollectionVersion);
            Assert.Null(move.BeforeItemId);
            Assert.Null(move.AfterItemId);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new TaskListItemDto { Id = 44, ListId = 9 }) };
        });
        await Create(handler).MoveOneStepAsync(11, 9, 44, 1, "39", new(7, 1), default);
        Assert.Equal(2, requests);
    }

    [Fact]
    public async Task StepMovePresentUnsupportedCapabilityNeverEnumeratesLegacyItems()
    {
        var requests = 0;
        using var handler = new Handler(_ =>
        {
            requests++;
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new PagingCapabilitiesDto(1, 50, 100, ["list-item-position"])) };
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(handler).MoveOneStepAsync(11, 9, 44, 1, "39", new(7, 1), default));
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task StepMoveOlderBackendRetainsCompletePinnedLegacyOrder()
    {
        var requests = 0;
        using var handler = new AsyncHandler(async request =>
        {
            requests++;
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities")) return new(HttpStatusCode.NotFound);
            if (request.Method == HttpMethod.Get)
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new PageDto<TaskListItemDto>(new TaskListItemDto[]
                {
                    new() { Id = 44, ListId = 9, SortOrder = 0 }, new() { Id = 55, ListId = 9, SortOrder = 1 }
                }, null, "v1")) };
            Assert.EndsWith("/workspaces/11/lists/9/items/reorder", request.RequestUri.AbsolutePath);
            using var body = System.Text.Json.JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            Assert.Equal(new[] { 55, 44 }, body.RootElement.GetProperty("orderedItemIds").EnumerateArray().Select(id => id.GetInt32()));
            return new(HttpStatusCode.NoContent);
        });
        await Create(handler).MoveOneStepAsync(11, 9, 44, 1, "legacy", new(7, 1), default);
        Assert.Equal(3, requests);
    }

    private sealed class AsyncHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }

    private sealed class Tokens(string value) : IApiAccessTokenProvider
    {
        public Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(value);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }
}
