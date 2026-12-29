using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.Workspaces;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class RemoteMigrationDiscoveryTests
{
    [Fact]
    public async Task DiscoveryRejectsSameAccountReauthenticationDuringIdentityRead()
    {
        long generation = 1;
        var session = Proxy<IBackendSessionService>((method, _) =>
        {
            if (method.Name == "get_AuthenticationGeneration") return generation;
            if (method.Name == "GetRememberedUser") { generation = 2; return new AuthUserDto { Id = 7 }; }
            return null;
        });
        using var handler = new DiscoveryHandler(false, HttpStatusCode.OK);
        using var http = new HttpClient(handler) { BaseAddress = new("https://synthetic.test/") };
        ICloudWorkspaceDiscoveryService source = new RemoteWorkspaceSelectionDataSource(new(http), session,
            Proxy<IApiAccessTokenProvider>((_, _) => throw new Exception("No token expected")));
        await Assert.ThrowsAsync<ClientBillingAccountChangedException>(() => source.LoadAsync(account: new(7, 1)));
        Assert.Equal(0, handler.Requests);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task NormalCatalogMapsTokenFailuresWithoutLosingOwnerFence(bool denied, bool replaceOwner)
    {
        long generation = 1;
        var session = Proxy<IBackendSessionService>((method, _) => method.Name switch
        { "get_AuthenticationGeneration" => generation, "GetRememberedUser" => new AuthUserDto { Id = 7 }, _ => null });
        using var handler = new DiscoveryHandler(false, HttpStatusCode.OK);
        using var http = new HttpClient(handler) { BaseAddress = new("https://synthetic.test/") };
        var tokens = Proxy<IApiAccessTokenProvider>((_, _) =>
        {
            if (replaceOwner) generation++;
            if (denied) throw new CloudEnvironmentAccessDeniedException();
            throw new CloudSessionRefreshUnavailableException("Synthetic unavailable refresh");
        });
        var source = new RemoteWorkspaceSelectionDataSource(new(http), session, tokens);
        if (replaceOwner) await Assert.ThrowsAsync<ClientBillingAccountChangedException>(() => source.LoadWorkspacesAsync(true));
        else
        {
            var result = await source.LoadWorkspacesAsync(true);
            Assert.Equal(denied ? WorkspaceCatalogState.EnvironmentAccessDenied : WorkspaceCatalogState.Unavailable, result.State);
            Assert.Empty(result.Workspaces);
        }
        Assert.Equal(0, handler.Requests);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task NormalCatalogPinsOriginalTokenAndRejectsReplacement(bool sameAccount, bool duringToken)
    {
        var id = 7;
        long generation = 1;
        void Replace() { generation++; if (!sameAccount) id = 99; }
        var session = Proxy<IBackendSessionService>((method, _) => method.Name switch
        {
            "get_AuthenticationGeneration" => generation,
            "GetRememberedUser" => new AuthUserDto { Id = id },
            _ => null
        });
        using var handler = new DiscoveryHandler(true, HttpStatusCode.OK, beforeResponse: request =>
        {
            Assert.Equal("synthetic-owner", request.Headers.Authorization?.Parameter);
            Replace();
        });
        var tokens = Proxy<IApiAccessTokenProvider>((_, _) =>
        {
            if (duringToken) Replace();
            return Task.FromResult<string?>("synthetic-owner");
        });
        using var http = new HttpClient(new AuthHeaderHandler(Proxy<IApiAccessTokenProvider>((_, _) => throw new Exception("Ambient credential read")))
        { InnerHandler = handler }) { BaseAddress = new("https://synthetic.test/") };
        var source = new RemoteWorkspaceSelectionDataSource(new(http), session, tokens);
        await Assert.ThrowsAsync<ClientBillingAccountChangedException>(() => source.LoadWorkspacesAsync(true));
        Assert.Equal(duringToken ? 0 : 1, handler.Requests);
        Assert.Equal(0, handler.CapacityChecks);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task CapacityFailureCannotReturnPreviousAccountCatalog(HttpStatusCode status)
    {
        long generation = 0;
        using var handler = new DiscoveryHandler(true, status, beforeResponse: request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("capacity")) generation++;
        });
        using var http = new HttpClient(handler) { BaseAddress = new("https://synthetic.test/") };
        var session = Proxy<IBackendSessionService>((method, _) => method.Name == "get_AuthenticationGeneration" ? generation : new AuthUserDto { Id = 7 });
        ICloudWorkspaceDiscoveryService discovery = new RemoteWorkspaceSelectionDataSource(new(http), session,
            Proxy<IApiAccessTokenProvider>((_, _) => Task.FromResult<string?>("synthetic")));
        await Assert.ThrowsAsync<ClientBillingAccountChangedException>(() => discovery.LoadAsync(account: new(7, 0)));
        Assert.Equal(3, handler.Requests);
    }

    [Fact]
    public async Task MissingDiscoveryTokenRequiresSignInWithoutAnonymousRequests()
    {
        using var handler = new DiscoveryHandler(false, HttpStatusCode.OK);
        using var http = new HttpClient(handler) { BaseAddress = new("https://synthetic.test/") };
        var session = Proxy<IBackendSessionService>((method, _) => method.Name == "get_AuthenticationGeneration" ? 0L : new AuthUserDto { Id = 7 });
        ICloudWorkspaceDiscoveryService discovery = new RemoteWorkspaceSelectionDataSource(new(http), session,
            Proxy<IApiAccessTokenProvider>((_, _) => Task.FromResult<string?>(null)));
        var result = await discovery.LoadAsync(account: new(7, 0));
        Assert.Equal(WorkspaceCatalogState.SignInRequired, result.State);
        Assert.Empty(result.Workspaces);
        Assert.Equal(0, handler.Requests);
    }

    [Theory]
    [InlineData("none", false)]
    [InlineData("capability", false)]
    [InlineData("token", false)]
    [InlineData("catalog", false)]
    [InlineData("capacity", false)]
    [InlineData("token", true)]
    [InlineData("capability", true)]
    [InlineData("catalog", true)]
    [InlineData("capacity", true)]
    public async Task DiscoveryPinsOriginalTokenAndRejectsSessionReplacement(string replacementPoint, bool sameAccount)
    {
        var accountId = 7;
        long generation = 0;
        var tokenReads = 0;
        var ambientReads = 0;
        void Replace() { generation++; if (!sameAccount) accountId = 99; }
        var session = Proxy<IBackendSessionService>((method, _) => method.Name switch
        {
            "get_AuthenticationGeneration" => generation,
            nameof(IBackendSessionService.GetRememberedUser) => new AuthUserDto { Id = accountId },
            _ => throw new InvalidOperationException(method.Name)
        });
        var tokens = Proxy<IApiAccessTokenProvider>((_, _) =>
        {
            tokenReads++;
            if (replacementPoint == "token") Replace();
            return Task.FromResult<string?>("synthetic-original");
        });
        using var handler = new DiscoveryHandler(false, HttpStatusCode.OK, beforeResponse: request =>
        {
            Assert.Equal("synthetic-original", request.Headers.Authorization?.Parameter);
            var point = request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/paging/capabilities" => "capability",
                "/api/v1/workspace-imports/capacity" => "capacity",
                _ => "catalog"
            };
            if (point == replacementPoint) Replace();
        });
        using var http = new HttpClient(new AuthHeaderHandler(Proxy<IApiAccessTokenProvider>((_, _) =>
        {
            ambientReads++;
            return Task.FromResult<string?>("synthetic-replacement");
        })) { InnerHandler = handler }) { BaseAddress = new("https://synthetic.test/") };
        ICloudWorkspaceDiscoveryService discovery = new RemoteWorkspaceSelectionDataSource(new KanbanApiClient(http), session, tokens);
        var pending = discovery.LoadAsync(account: new(7, 0));
        if (replacementPoint == "none") Assert.True((await pending).IsAvailable);
        else await Assert.ThrowsAsync<ClientBillingAccountChangedException>(() => pending);
        Assert.Equal(1, tokenReads);
        Assert.Equal(0, ambientReads);
        Assert.Equal(replacementPoint switch { "token" => 0, "capability" => 1, "catalog" => 2, _ => 3 }, handler.Requests);
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, AccountPlanViewModelCloudWorkspaceTests.ConfigurableProxy>();
        ((AccountPlanViewModelCloudWorkspaceTests.ConfigurableProxy)(object)proxy).Handler = (method, args) =>
        {
            if (typeof(T) == typeof(IBackendSessionService) && method.Name == nameof(IBackendSessionService.CommitAccountState))
            {
                var user = (AuthUserDto?)handler(typeof(IBackendSessionService).GetMethod(nameof(IBackendSessionService.GetRememberedUser))!, null);
                var generation = (long)handler(typeof(IBackendSessionService).GetProperty(nameof(IBackendSessionService.AuthenticationGeneration))!.GetMethod!, null)!;
                if (user?.Id != (int)args![0]! || generation != (long)args[1]!) throw new OperationCanceledException();
                ((Action)args[2]!)();
                return null;
            }
            return handler(method, args);
        };
        return proxy;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnvironmentAccessLostAfterCatalogRead_ReturnsRestrictedStateWithoutCachedWorkspaces(bool existing)
    {
        using var handler = new DiscoveryHandler(existing, HttpStatusCode.Forbidden, CloudEnvironmentAccessDeniedException.ErrorCode);
        using var http = new HttpClient(handler) { BaseAddress = new("https://synthetic.test/") };
        ICloudWorkspaceDiscoveryService discovery = new RemoteWorkspaceSelectionDataSource(new KanbanApiClient(http));
        var result = await discovery.LoadAsync(CancellationToken.None);
        Assert.Equal(WorkspaceCatalogState.EnvironmentAccessDenied, result.State);
        Assert.False(result.IsAvailable);
        Assert.Empty(result.Workspaces);
        Assert.False(result.CanReuseEmptyWorkspacesForImport);
        Assert.Equal(CloudEnvironmentAccessDeniedException.SafeMessage, result.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OtherForbiddenCode_IsNotMisrepresentedAsEnvironmentRestriction(bool existing)
    {
        using var handler = new DiscoveryHandler(existing, HttpStatusCode.Forbidden, "other_policy_denied");
        using var http = new HttpClient(handler) { BaseAddress = new("https://synthetic.test/") };
        ICloudWorkspaceDiscoveryService discovery = new RemoteWorkspaceSelectionDataSource(new KanbanApiClient(http));
        var result = await discovery.LoadAsync(CancellationToken.None);
        Assert.NotEqual(WorkspaceCatalogState.EnvironmentAccessDenied, result.State);
        Assert.Equal(existing, result.IsAvailable);
        Assert.False(result.CanReuseEmptyWorkspacesForImport);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SessionExpiresAfterCatalogRead_RequiresSignInWithoutCachedWorkspaces(bool existing)
    {
        using var handler = new DiscoveryHandler(existing, HttpStatusCode.Unauthorized);
        using var http = new HttpClient(handler) { BaseAddress = new("https://synthetic.test/") };
        ICloudWorkspaceDiscoveryService discovery = new RemoteWorkspaceSelectionDataSource(new KanbanApiClient(http));
        var result = await discovery.LoadAsync(CancellationToken.None);
        Assert.Equal(WorkspaceCatalogState.SignInRequired, result.State);
        Assert.False(result.IsAvailable);
        Assert.Empty(result.Workspaces);
        Assert.False(result.CanReuseEmptyWorkspacesForImport);
        Assert.Contains("Sign in", result.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AccessLostAfterCatalogRead_ReturnsAccessRequiredWithoutCachedWorkspaces(bool existing)
    {
        using var handler = new DiscoveryHandler(existing, HttpStatusCode.PaymentRequired);
        using var http = new HttpClient(handler) { BaseAddress = new("https://synthetic.test/") };
        ICloudWorkspaceDiscoveryService discovery = new RemoteWorkspaceSelectionDataSource(new KanbanApiClient(http));
        var result = await discovery.LoadAsync(CancellationToken.None);
        Assert.Equal(WorkspaceCatalogState.AccessRequired, result.State);
        Assert.False(result.IsAvailable);
        Assert.Empty(result.Workspaces);
        Assert.Contains("Cloud access has ended", result.Message);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.NotFound)]
    [InlineData(true, HttpStatusCode.NotFound)]
    [InlineData(false, HttpStatusCode.ServiceUnavailable)]
    [InlineData(true, HttpStatusCode.ServiceUnavailable)]
    [InlineData(false, HttpStatusCode.InternalServerError)]
    [InlineData(true, HttpStatusCode.InternalServerError)]
    [InlineData(false, HttpStatusCode.TooManyRequests)]
    [InlineData(true, HttpStatusCode.TooManyRequests)]
    public async Task UnverifiedCapacity_BlocksNewMoveButPreservesExistingCatalog(bool existing, HttpStatusCode status)
    {
        using var handler = new DiscoveryHandler(existing, status);
        using var http = new HttpClient(handler) { BaseAddress = new("https://synthetic.test/") };
        ICloudWorkspaceDiscoveryService discovery = new RemoteWorkspaceSelectionDataSource(new KanbanApiClient(http));
        var result = await discovery.LoadAsync(CancellationToken.None);
        Assert.Equal(1, handler.CapacityChecks);
        Assert.Equal(existing, result.IsAvailable);
        Assert.False(result.CanReuseEmptyWorkspacesForImport);
        if (existing) Assert.Equal(41, Assert.Single(result.Workspaces).Id);
        else Assert.Contains("Nothing has been moved", result.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VerifiedEmptyCapacity_AllowsMigrationDiscovery(bool existing)
    {
        using var handler = new DiscoveryHandler(existing, HttpStatusCode.OK);
        using var http = new HttpClient(handler) { BaseAddress = new("https://synthetic.test/") };
        ICloudWorkspaceDiscoveryService discovery = new RemoteWorkspaceSelectionDataSource(new KanbanApiClient(http));
        var result = await discovery.LoadAsync(CancellationToken.None);
        Assert.True(result.IsAvailable);
        Assert.True(result.CanReuseEmptyWorkspacesForImport);
        Assert.Equal(1, handler.CapacityChecks);
    }

    [Theory]
    [InlineData(2, 1, 4, true)]
    [InlineData(2, 0, 4, false)]
    [InlineData(2, 3, 0, false)]
    [InlineData(2, -1, 0, false)]
    [InlineData(2, 1, -1, false)]
    [InlineData(1, 1, 0, false)]
    public async Task ReusableSlotBesidePopulatedWorkspaceIsDiscoverable_OnlyWithConsistentCapacity(
        int capacityWorkspaces, int reusable, int boards, bool expected)
    {
        using var handler = new DiscoveryHandler(true, HttpStatusCode.OK, workspaceCount: 2,
            capacity: new(capacityWorkspaces, boards, 6, 1, 2, reusable));
        using var http = new HttpClient(handler) { BaseAddress = new("https://synthetic.test/") };
        ICloudWorkspaceDiscoveryService discovery = new RemoteWorkspaceSelectionDataSource(new KanbanApiClient(http));
        var result = await discovery.LoadAsync(CancellationToken.None);
        Assert.True(result.IsAvailable);
        Assert.Single(result.Workspaces);
        Assert.Equal(expected, result.CanReuseEmptyWorkspacesForImport);
    }

    [Theory]
    [InlineData(1, 0, 0, 0, 0, 0)]
    [InlineData(0, 1, 0, 0, 0, 0)]
    [InlineData(0, 0, 1, 0, 0, 0)]
    [InlineData(0, 0, 0, 1, 0, 0)]
    [InlineData(0, 0, 0, 0, 1, 0)]
    [InlineData(0, 0, 0, 0, 0, 1)]
    [InlineData(0, -1, 0, 0, 0, 0)]
    [InlineData(0, 0, -1, 0, 0, 0)]
    [InlineData(0, 0, 0, -1, 0, 0)]
    [InlineData(0, 0, 0, 0, -1, 0)]
    [InlineData(0, 0, 0, 0, 0, -1)]
    public async Task InconsistentEmptyCapacity_CannotOfferInitialMove(
        int workspaces, int boards, int tasks, int lists, int items, int reusable)
    {
        using var handler = new DiscoveryHandler(false, HttpStatusCode.OK,
            capacity: new(workspaces, boards, tasks, lists, items, reusable));
        using var http = new HttpClient(handler) { BaseAddress = new("https://synthetic.test/") };
        ICloudWorkspaceDiscoveryService discovery = new RemoteWorkspaceSelectionDataSource(new KanbanApiClient(http));
        var result = await discovery.LoadAsync(CancellationToken.None);
        Assert.Equal(WorkspaceCatalogState.Unavailable, result.State);
        Assert.False(result.CanReuseEmptyWorkspacesForImport);
        Assert.Empty(result.Workspaces);
        Assert.Contains("Nothing has been moved", result.Message);
    }

    [Fact]
    public async Task ThousandWorkspaces_UsesOneExistenceRowAndWholeCapacityWithoutFollowingCursor()
    {
        using var handler = new DiscoveryHandler(true, HttpStatusCode.OK, workspaceCount: 1000,
            capacity: new(1000, 3000, 5000, 20, 200, 1),
            transformProbe: page => page with { Items = [new() { Id = 41, BoardCount = 3 }] });
        using var http = new HttpClient(handler) { BaseAddress = new("https://synthetic.test/") };
        ICloudWorkspaceDiscoveryService discovery = new RemoteWorkspaceSelectionDataSource(new(http));

        var result = await discovery.LoadAsync();

        Assert.True(result.IsAvailable);
        Assert.True(result.CanReuseEmptyWorkspacesForImport);
        Assert.Equal(41, Assert.Single(result.Workspaces).Id);
        Assert.Equal(3, Assert.Single(result.Workspaces).BoardCount);
        Assert.Equal(3, handler.Requests);
        Assert.Equal(1, handler.WorkspaceReads);
        Assert.Equal(1, handler.CapacityChecks);
        Assert.Equal(1, handler.ProbeReads);
    }

    [Fact]
    public async Task RepeatedOwnedDiscovery_ReusesOnlyCapabilitiesAndReadsFreshCountAndCapacity()
    {
        var session = Proxy<IBackendSessionService>((method, _) => method.Name switch
        {
            "get_AuthenticationGeneration" => 1L,
            "GetRememberedUser" => new AuthUserDto { Id = 7 },
            _ => null
        });
        using var handler = new DiscoveryHandler(true, HttpStatusCode.OK, workspaceCount: 1000,
            capacity: new(1000, 3000, 5000, 20, 200, 1));
        using var http = new HttpClient(new AuthHeaderHandler(
            Proxy<IApiAccessTokenProvider>((_, _) => throw new Exception("Ambient credential read")))
        { InnerHandler = handler }) { BaseAddress = new("https://synthetic.test/") };
        ICloudWorkspaceDiscoveryService discovery = new RemoteWorkspaceSelectionDataSource(new(http), session,
            Proxy<IApiAccessTokenProvider>((_, _) => Task.FromResult<string?>("synthetic-original")));

        Assert.True((await discovery.LoadAsync(account: new(7, 1))).CanReuseEmptyWorkspacesForImport);
        Assert.True((await discovery.LoadAsync(account: new(7, 1))).CanReuseEmptyWorkspacesForImport);

        Assert.Equal(5, handler.Requests);
        Assert.Equal(2, handler.ProbeReads);
        Assert.Equal(2, handler.CapacityChecks);
    }

    [Theory]
    [InlineData("/api/v1/paging/capabilities", false, 1)]
    [InlineData("/api/v1/workspaces", false, 2)]
    [InlineData("/api/v1/workspace-imports/capacity", false, 3)]
    [InlineData("/api/v1/paging/capabilities", true, 1)]
    [InlineData("/api/v1/workspaces", true, 2)]
    [InlineData("/api/v1/workspace-imports/capacity", true, 3)]
    public async Task HeldDiscoveryResponse_CannotPublishOrContinueForReplacementOwner(
        string heldPath, bool sameAccount, int expectedRequests)
    {
        var id = 7;
        long generation = 1;
        var session = Proxy<IBackendSessionService>((method, _) => method.Name switch
        {
            "get_AuthenticationGeneration" => generation,
            "GetRememberedUser" => new AuthUserDto { Id = id },
            _ => null
        });
        using var handler = new DiscoveryHandler(true, HttpStatusCode.OK, beforeResponse: request =>
            Assert.Equal("synthetic-original", request.Headers.Authorization?.Parameter));
        using var held = new HeldDiscoveryResponse(heldPath) { InnerHandler = handler };
        using var http = new HttpClient(new AuthHeaderHandler(
            Proxy<IApiAccessTokenProvider>((_, _) => throw new Exception("Ambient credential read")))
        { InnerHandler = held }) { BaseAddress = new("https://synthetic.test/") };
        ICloudWorkspaceDiscoveryService discovery = new RemoteWorkspaceSelectionDataSource(new(http), session,
            Proxy<IApiAccessTokenProvider>((_, _) => Task.FromResult<string?>("synthetic-original")));
        var pending = discovery.LoadAsync(account: new(7, 1));
        try
        {
            await held.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            generation++;
            if (!sameAccount) id = 99;
            held.Release.TrySetResult();
            await Assert.ThrowsAsync<ClientBillingAccountChangedException>(() => pending);
            Assert.Equal(expectedRequests, handler.Requests);
        }
        finally
        {
            held.Release.TrySetResult();
            try { await pending.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (ClientBillingAccountChangedException) { }
        }
    }

    private sealed class HeldDiscoveryResponse(string path) : DelegatingHandler
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            if (request.RequestUri!.AbsolutePath == path)
            {
                Entered.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
            return response;
        }
    }

    [Theory]
    [InlineData("missing-count")]
    [InlineData("negative-count")]
    [InlineData("empty-version")]
    [InlineData("anchored")]
    [InlineData("missing-row")]
    [InlineData("null-items")]
    [InlineData("null-row")]
    [InlineData("extra-row")]
    [InlineData("invalid-id")]
    [InlineData("archived-row")]
    [InlineData("missing-cursor")]
    [InlineData("blank-cursor")]
    [InlineData("unexpected-cursor")]
    [InlineData("zero-with-row")]
    public async Task InvalidExistenceProof_DoesNotTreatPartialRowsAsEmptyOrAllowImport(string shape)
    {
        using var handler = new DiscoveryHandler(true, HttpStatusCode.OK, workspaceCount: 1000,
            transformProbe: page => InvalidProbe(page, shape));
        using var http = new HttpClient(handler) { BaseAddress = new("https://synthetic.test/") };
        ICloudWorkspaceDiscoveryService discovery = new RemoteWorkspaceSelectionDataSource(new(http));

        var result = await discovery.LoadAsync();

        Assert.Equal(WorkspaceCatalogState.Unavailable, result.State);
        Assert.Empty(result.Workspaces);
        Assert.False(result.CanReuseEmptyWorkspacesForImport);
        Assert.Contains("Nothing has been moved", result.Message);
        Assert.Equal(2, handler.Requests);
        Assert.Equal(0, handler.CapacityChecks);
    }

    private static PageDto<WorkspaceDto> InvalidProbe(PageDto<WorkspaceDto> page, string shape) => shape switch
    {
        "missing-count" => page with { TotalCount = null },
        "negative-count" => page with { TotalCount = -1 },
        "empty-version" => page with { CollectionVersion = " " },
        "anchored" => page with { IsAnchoredWindow = true },
        "missing-row" => page with { Items = [] },
        "null-items" => page with { Items = null! },
        "null-row" => page with { Items = [null!] },
        "extra-row" => page with { Items = [new() { Id = 41 }, new() { Id = 42 }] },
        "invalid-id" => page with { Items = [new() { Id = 0 }] },
        "archived-row" => page with { Items = [new() { Id = 41, ArchivedAt = DateTimeOffset.UnixEpoch }] },
        "missing-cursor" => page with { NextCursor = null },
        "blank-cursor" => page with { NextCursor = " " },
        "unexpected-cursor" => page with { TotalCount = 1 },
        "zero-with-row" => page with { TotalCount = 0, NextCursor = null },
        _ => throw new ArgumentOutOfRangeException(nameof(shape))
    };

    [Theory]
    [InlineData(HttpStatusCode.OK, false, 1)]
    [InlineData(HttpStatusCode.OK, true, 2)]
    [InlineData(HttpStatusCode.NotFound, true, 1)]
    public async Task UnsupportedWorkspacePaging_DoesNotFallBackToCompleteCatalog(
        HttpStatusCode status, bool supportsWorkspaces, int version)
    {
        using var handler = new DiscoveryHandler(true, HttpStatusCode.OK,
            capabilityStatus: status, supportsWorkspaces: supportsWorkspaces, capabilityVersion: version);
        using var http = new HttpClient(handler) { BaseAddress = new("https://synthetic.test/") };
        ICloudWorkspaceDiscoveryService discovery = new RemoteWorkspaceSelectionDataSource(new(http));

        var result = await discovery.LoadAsync();

        Assert.Equal(WorkspaceCatalogState.Unavailable, result.State);
        Assert.False(result.CanReuseEmptyWorkspacesForImport);
        Assert.Empty(result.Workspaces);
        Assert.Equal(1, handler.Requests);
        Assert.Equal(0, handler.WorkspaceReads);
        Assert.Equal(0, handler.CapacityChecks);
    }

    private sealed class DiscoveryHandler(bool existing, HttpStatusCode capacityStatus, string? capacityErrorCode = null,
        int? workspaceCount = null, WorkspaceImportCapacityDto? capacity = null, Action<HttpRequestMessage>? beforeResponse = null,
        Func<PageDto<WorkspaceDto>, PageDto<WorkspaceDto>>? transformProbe = null,
        HttpStatusCode capabilityStatus = HttpStatusCode.OK, bool supportsWorkspaces = true, int capabilityVersion = 1) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        public int CapacityChecks { get; private set; }
        public int WorkspaceReads { get; private set; }
        public int ProbeReads { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Requests++;
            beforeResponse?.Invoke(request);
            if (request.RequestUri!.AbsolutePath == "/api/v1/paging/capabilities")
                return Task.FromResult(new HttpResponseMessage(capabilityStatus)
                {
                    Content = JsonContent.Create(new PagingCapabilitiesDto(capabilityVersion, 50, 100,
                        supportsWorkspaces ? ["workspaces"] : []))
                });
            if (request.RequestUri!.AbsolutePath == "/api/v1/workspaces")
            {
                WorkspaceReads++;
                var count = workspaceCount ?? (existing ? 1 : 0);
                var isProbe = request.RequestUri.Query.Split('&').Any(value => value.TrimStart('?') == "pageSize=1");
                if (isProbe)
                {
                    ProbeReads++;
                    Assert.DoesNotContain("cursor=", request.RequestUri.Query);
                    Assert.Contains("archive=active", request.RequestUri.Query);
                    Assert.DoesNotContain("query=", request.RequestUri.Query);
                }
                var page = new PageDto<WorkspaceDto>(Enumerable.Range(0, isProbe ? Math.Min(count, 1) : count)
                    .Select(index => new WorkspaceDto { Id = 41 + index }).ToArray(),
                    isProbe && count > 1 ? "synthetic-next" : null, "v1", count);
                if (isProbe && transformProbe is not null) page = transformProbe(page);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(page)
                });
            }
            Assert.Equal("/api/v1/workspace-imports/capacity", request.RequestUri.AbsolutePath);
            CapacityChecks++;
            return Task.FromResult(new HttpResponseMessage(capacityStatus)
            {
                Content = capacityErrorCode is not null ? JsonContent.Create(new { code = capacityErrorCode }) :
                    JsonContent.Create(capacity ?? new WorkspaceImportCapacityDto(existing ? 1 : 0, 0, 0, 0, 0, existing ? 1 : 0))
            });
        }
    }
}
