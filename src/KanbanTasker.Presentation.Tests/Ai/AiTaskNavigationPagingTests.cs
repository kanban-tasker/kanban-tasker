using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class AiConversationLibraryPagingTests
{
    [Fact]
    public async Task TaskResultDoesNotDispatchAfterOwnerChangesDuringTokenAcquisition()
    {
        var token = new TaskCompletionSource<string?>();
        var handler = new TaskNavigationHandler();
        var fixture = NavigationFixture(handler, new NavigationToken { Token = token.Task });
        var read = fixture.Model.OpenReadResultTaskAsync(new(3, 99, 42));
        fixture.Session.AccountId = 99;
        fixture.Session.Generation++;
        token.SetResult("replacement-token");
        await read;
        Assert.Empty(handler.Paths);
        Assert.Empty(fixture.Navigation.Targets);
        fixture.Model.CancelContextReads();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TaskResultUsesPinnedMetadataOrExplicitLegacyAbsence(bool legacy)
    {
        var handler = new TaskNavigationHandler { CapabilityStatus = legacy ? HttpStatusCode.NotFound : HttpStatusCode.OK };
        var fixture = NavigationFixture(handler);
        await fixture.Model.OpenReadResultTaskAsync(new(3, 99, 42));
        Assert.Equal(8, Assert.Single(fixture.Navigation.Targets).BoardId);
        Assert.Equal(2, handler.Paths.Count);
        Assert.EndsWith(legacy ? "/tasks/42" : "/tasks/42/metadata", handler.Paths[1]);
        Assert.All(handler.Tokens, token => Assert.Equal("owner-token", token));
        fixture.Model.CancelContextReads();
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(503)]
    [InlineData(200)]
    public async Task TaskResultDoesNotFallbackOnFailedOrUnsupportedPresentCapability(int status)
    {
        var handler = new TaskNavigationHandler { CapabilityStatus = (HttpStatusCode)status, SupportsMetadata = false };
        var fixture = NavigationFixture(handler);
        await fixture.Model.OpenReadResultTaskAsync(new(3, 99, 42));
        Assert.Single(handler.Paths);
        Assert.Empty(fixture.Navigation.Targets);
        fixture.Model.CancelContextReads();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TaskResultCannotNavigateOrPublishAfterAccountOrWorkspaceReplacement(bool duringCapability)
    {
        var delayed = new TaskCompletionSource<HttpResponseMessage>();
        var handler = new TaskNavigationHandler { Delayed = delayed.Task, DelayCapability = duringCapability };
        var fixture = NavigationFixture(handler);
        var read = fixture.Model.OpenReadResultTaskAsync(new(3, 99, 42));
        await handler.Started.Task;
        if (duringCapability)
        {
            fixture.Workspace.ChangeWorkspace(99);
            fixture.Workspace.ChangeWorkspace(3);
        }
        else
        {
            fixture.Session.AccountId = 99;
            fixture.Session.Generation++;
        }
        fixture.Model.Status = "Replacement owner feedback";
        delayed.SetResult(duringCapability ? new(HttpStatusCode.NotFound) : TaskNavigationHandler.TaskResponse());
        await read;
        Assert.Empty(fixture.Navigation.Targets);
        Assert.Equal("Replacement owner feedback", fixture.Model.Status);
        Assert.Equal(duringCapability ? 1 : 2, handler.Paths.Count);
        fixture.Model.CancelContextReads();
    }

    private static (KanbanTasker.Presentation.ViewModels.AiAssistantViewModel Model, NavigationRecorder Navigation,
        ContextWorkspace Workspace, AiAssistantCheckoutFeedbackTests.Proxy Session) NavigationFixture(TaskNavigationHandler handler,
            NavigationToken? tokens = null)
    {
        var navigation = DispatchProxy.Create<INavigationService, NavigationRecorder>();
        var workspace = DispatchProxy.Create<IWorkspaceSelectionService, ContextWorkspace>();
        var session = Stub<IBackendSessionService>();
        var context = DispatchProxy.Create<IPagedContext, ContextSource>();
        var tokenProvider = tokens ?? new NavigationToken();
        var authentication = new AuthHeaderHandler(tokenProvider) { InnerHandler = handler };
        var model = Create(Stub<IClientAiConversationStore>(), session, workspace, context,
            api: new(new HttpClient(authentication) { BaseAddress = new("https://fixture.invalid/") }),
            navigation: navigation, tokens: tokenProvider);
        return (model, (NavigationRecorder)(object)navigation, (ContextWorkspace)(object)workspace,
            (AiAssistantCheckoutFeedbackTests.Proxy)(object)session);
    }

    private sealed class NavigationToken : IApiAccessTokenProvider
    {
        public Task<string?> Token { get; init; } = Task.FromResult<string?>("owner-token");
        public Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) => Token;
    }

    public class NavigationRecorder : DispatchProxy
    {
        public List<BoardNavigationRequest> Targets { get; } = [];
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "NavigateTo" && args?.LastOrDefault() is BoardNavigationRequest target) Targets.Add(target);
            return null;
        }
    }

    private sealed class TaskNavigationHandler : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];
        public List<string?> Tokens { get; } = [];
        public HttpStatusCode CapabilityStatus { get; init; } = HttpStatusCode.OK;
        public bool SupportsMetadata { get; init; } = true;
        public bool DelayCapability { get; init; }
        public Task<HttpResponseMessage>? Delayed { get; init; }
        public TaskCompletionSource Started { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/v1/ai/availability")
            {
                Assert.Null(request.Headers.Authorization);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { available = true, reason = (string?)null, policyVersion = "synthetic-test" })
                });
            }
            Paths.Add(path);
            Tokens.Add(request.Headers.Authorization?.Parameter);
            var capability = path.EndsWith("/capabilities", StringComparison.Ordinal);
            if (Delayed is not null && capability == DelayCapability) { Started.TrySetResult(); return Delayed; }
            return Task.FromResult(capability ? new HttpResponseMessage(CapabilityStatus)
            {
                Content = JsonContent.Create(new { version = 1, collections = SupportsMetadata ? new[] { "task-metadata" } : [] })
            } : TaskResponse());
        }

        public static HttpResponseMessage TaskResponse() => new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new TaskMetadataDto { Id = 42, BoardId = 8 })
        };
    }
}
