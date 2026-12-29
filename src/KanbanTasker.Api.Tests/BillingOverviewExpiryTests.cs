using System.Net;
using System.Reflection;
using KanbanTasker.Api.Billing;
using KanbanTasker.Api.Controllers;
using KanbanTasker.Api.Diagnostics;
using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.DataAccess.Repositories.Ef;
using KanbanTasker.DataAccess.SharedState;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Tests;

public sealed class BillingOverviewExpiryTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task OverviewRejectsStalePaidResultAndSpacesOneNewReadAfterVerification(bool refresh, bool shared)
    {
        using var factory = new TestDbFactory();
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var authority = new EfBillingCacheGenerationRepository(factory);
        var writes = new List<string>();
        var store = Stub<ISharedBillingReadRepository>(method =>
        {
            if (method == nameof(ISharedBillingReadRepository.ReadFreshAsync)) return Task.FromResult<byte[]?>(null);
            if (method == nameof(ISharedBillingReadRepository.ReadOrClaimAsync))
                return Task.FromResult(new SharedBillingReadEntry((int)SharedBillingReadState.Owner, null));
            writes.Add(method);
            return Task.FromResult(true);
        });
        IBillingReadCache readsCache = shared
            ? new PostgresBillingReadCache(store, new PostgresSharedStateOptions(), NullLogger<PostgresBillingReadCache>.Instance)
            : new BillingReadCache(memory);
        var cache = new BillingAccountReadCache(readsCache, authority, NullLogger.Instance);
        await using (var db = factory.CreateDbContext())
        {
            db.UserProfiles.Add(new UserProfileEntity { Id = 1, SubjectId = "subscriber" });
            await db.SaveChangesAsync();
        }

        var profiles = 0;
        var reads = 0;
        var mutation = Guid.Empty;
        Task<BillingStatus> Read() => cache.ReadAsync("1", "status", TimeSpan.FromMinutes(1), async () =>
        {
            if (++reads == 1)
            {
                mutation = await authority.BeginMutationAsync(1, BillingCacheMutationKind.GooglePlay, default);
                return new BillingStatus("example", "1", "paid", "active", null, false, null);
            }
            return new BillingStatus("example", "1", "free", "expired", null, false, null);
        }, default, forceRefresh: refresh);

        using var services = new ServiceCollection().AddControllers().Services.BuildServiceProvider();
        var first = Controller(services, Read, () => profiles++);
        var rejected = await first.GetOverview(refresh, default);
        var problem = Assert.IsType<ProblemDetails>(Assert.IsType<ObjectResult>(rejected.Result).Value);
        Assert.Equal(503, problem.Status);
        Assert.Equal("billing_access_refresh_required", problem.Extensions["code"]);
        Assert.Equal("3", first.Response.Headers.RetryAfter.ToString());
        Assert.Equal(1, reads);
        Assert.Equal(1, profiles);
        Assert.Equal(0, memory.Count);
        if (shared) Assert.Equal([nameof(ISharedBillingReadRepository.AbandonAsync)], writes);

        // A GET crossing the *end* of the same write must also reject stale data,
        // but no longer needs the pending-write delay.
        var closing = Controller(services, () => cache.ReadAsync("1", "status", TimeSpan.FromMinutes(1), async () =>
        {
            await authority.CompleteMutationAsync(1, mutation, default);
            return new BillingStatus("example", "1", "paid", "active", null, false, null);
        }, default));
        Assert.Equal(503, Assert.IsType<ObjectResult>((await closing.GetOverview(refresh, default)).Result).StatusCode);
        Assert.Equal("1", closing.Response.Headers.RetryAfter.ToString());
        Assert.Equal(0, memory.Count);

        var next = Controller(services, Read, () => profiles++);
        var result = await next.GetOverview(refresh, default);
        var fresh = Assert.IsType<BillingController.BillingOverviewResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal("free", fresh.Status.PlanCode);
        Assert.Equal(2, reads);
        Assert.Equal(2, profiles);
        Assert.False(next.Response.Headers.ContainsKey("Retry-After"));
        if (shared)
            Assert.Equal([nameof(ISharedBillingReadRepository.AbandonAsync), nameof(ISharedBillingReadRepository.PublishAsync)], writes);
        else
            Assert.Equal(1, memory.Count);
    }

    [Theory]
    [InlineData(401, "unauthorized", 0)]
    [InlineData(402, "payment_required", 0)]
    [InlineData(403, "forbidden", 0)]
    [InlineData(429, "throttled", 17)]
    [InlineData(503, "billing_cache_authority_unavailable", 1)]
    [InlineData(503, "billing_access_refresh_required", 1)]
    public async Task OtherFailuresKeepTheirOriginalStatusAndRetryAdvice(int status, string code, int seconds)
    {
        using var services = new ServiceCollection().AddControllers().Services.BuildServiceProvider();
        var error = new BillingGatewayException((HttpStatusCode)status, "Test", "Test", null, null, code,
            seconds == 0 ? null : TimeSpan.FromSeconds(seconds));
        var controller = Controller(services, () => Task.FromException<BillingStatus>(error));
        var result = await controller.GetOverview(true, default);
        Assert.Equal(status, Assert.IsType<ObjectResult>(result.Result).StatusCode);
        Assert.Equal(seconds == 0 ? "" : seconds.ToString(), controller.Response.Headers.RetryAfter.ToString());
    }

    [Fact]
    public async Task WrappedStorageFailureUsesOverviewDelayWithoutChangingOtherReaders()
    {
        using var services = new ServiceCollection().AddControllers().Services.BuildServiceProvider();
        var error = new BillingGatewayException(HttpStatusCode.ServiceUnavailable, "Changed", "Changed", null, null,
            "billing_access_refresh_required", TimeSpan.FromSeconds(1))
        {
            CacheRejectionReason = BillingCacheRejectionReason.AccountGenerationChanged, MutationPending = true
        };
        var overview = Controller(services, Free, storageError:
            new BillingFeatureDeniedException("workspace_access", "Unavailable", "unavailable", error));
        var rejected = await overview.GetOverview(true, default);
        Assert.Equal(503, Assert.IsType<ObjectResult>(rejected.Result).StatusCode);
        Assert.Equal("3", overview.Response.Headers.RetryAfter.ToString());

        var controller = Controller(services, () => Task.FromException<BillingStatus>(error));
        var result = await controller.GetStatus(true, default);
        Assert.Equal(503, Assert.IsType<ObjectResult>(result.Result).StatusCode);
        Assert.Equal("1", controller.Response.Headers.RetryAfter.ToString());
    }

    [Fact]
    public async Task ActualFeatureDenialDoesNotGainRetryAdvice()
    {
        using var services = new ServiceCollection().AddControllers().Services.BuildServiceProvider();
        var controller = Controller(services, Free, storageError: new BillingFeatureDeniedException("attachments", "Denied"));
        var result = await controller.GetOverview(false, default);
        Assert.Equal(402, Assert.IsType<ObjectResult>(result.Result).StatusCode);
        Assert.False(controller.Response.Headers.ContainsKey("Retry-After"));
    }

    [Theory]
    [InlineData("canceled", "active", true)]
    [InlineData("expired", "trialing", false)]
    [InlineData("active", "canceled", false)]
    [InlineData("trialing", "expired", true)]
    public async Task OverviewRechecksBothSidesWhenAPlayPeriodChangesMidRead(
        string previous, string current, bool refresh)
    {
        using var services = new ServiceCollection().AddControllers().Services.BuildServiceProvider();
        var reads = 0;
        var snapshots = 0;
        var statusFlags = new List<bool>();
        var creditFlags = new List<bool>();
        var storageReads = 0;
        var controller = Controller(services,
            () => Task.FromResult(PlayStatus(++reads == 1 ? previous : current)),
            snapshot: () => Snapshot(current, ++snapshots),
            observe: (name, args) =>
            {
                if (name == nameof(IBillingGateway.GetStatusAsync)) statusFlags.Add(Assert.IsType<bool>(args![1]));
                if (name == nameof(IBillingAiCreditSnapshotService.ReadAsync)) creditFlags.Add(Assert.IsType<bool>(args![2]));
                if (name == nameof(IAttachmentStorageUsageService.GetUsageAsync)) storageReads++;
            });
        var result = await controller.GetOverview(refresh, default);
        var fresh = Assert.IsType<BillingController.BillingOverviewResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(current, fresh.Status.SubscriptionStatus);
        Assert.Equal(current, fresh.Entitlements.SubscriptionStatus);
        Assert.Equal(2, reads);
        Assert.Equal(2, snapshots);
        Assert.Equal([refresh, true], statusFlags);
        Assert.Equal([refresh, true], creditFlags);
        Assert.Equal(1, storageReads);
        Assert.Equal(2, fresh.Entitlements.Features["attempt"]);
        Assert.Equal(current is "active" or "trialing" ? "play_store" : "checkout", fresh.Status.ManagementMode);
    }

    [Theory]
    [InlineData(401, "unauthorized", 0)]
    [InlineData(402, "payment_required", 0)]
    [InlineData(403, "forbidden", 0)]
    [InlineData(429, "throttled", 17)]
    [InlineData(503, "billing_cache_authority_unavailable", 1)]
    public async Task PlayRecheckPreservesDenialAndRetryAdvice(int status, string code, int seconds)
    {
        using var services = new ServiceCollection().AddControllers().Services.BuildServiceProvider();
        var error = new BillingGatewayException((HttpStatusCode)status, "Test", "Test", null, null, code,
            seconds == 0 ? null : TimeSpan.FromSeconds(seconds));
        var reads = 0;
        var controller = Controller(services, () => ++reads == 1
            ? Task.FromResult(PlayStatus("canceled")) : Task.FromException<BillingStatus>(error),
            snapshot: () => Snapshot("active", 1));
        var result = await controller.GetOverview(false, default);
        Assert.Equal(status, Assert.IsType<ObjectResult>(result.Result).StatusCode);
        Assert.Equal(seconds == 0 ? "" : seconds.ToString(), controller.Response.Headers.RetryAfter.ToString());
        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task PersistentPlayDisagreementNeverPublishesAStaleGrant()
    {
        using var services = new ServiceCollection().AddControllers().Services.BuildServiceProvider();
        var reads = 0;
        var controller = Controller(services,
            () => { reads++; return Task.FromResult(PlayStatus("canceled")); },
            snapshot: () => Snapshot("active", 1));
        var result = await controller.GetOverview(false, default);
        var error = Assert.IsType<ProblemDetails>(Assert.IsType<ObjectResult>(result.Result).Value);
        Assert.Equal(503, error.Status);
        Assert.Equal("billing_snapshot_transition", error.Extensions["code"]);
        Assert.Equal(2, reads);
    }

    [Theory]
    [InlineData("active", false)]
    [InlineData("active", true)]
    [InlineData("canceled", false)]
    [InlineData("past_due", false)]
    public async Task ConsistentPlayOverviewDoesNotPerformExtraReads(string state, bool scheduled)
    {
        using var services = new ServiceCollection().AddControllers().Services.BuildServiceProvider();
        var reads = 0;
        var snapshots = 0;
        var controller = Controller(services, () =>
        {
            reads++;
            return Task.FromResult(PlayStatus(state) with { CancelAtPeriodEnd = scheduled });
        }, snapshot: () => Snapshot(state, ++snapshots));
        var result = await controller.GetOverview(true, default);
        var current = Assert.IsType<BillingController.BillingOverviewResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(state, current.Status.SubscriptionStatus);
        Assert.Equal(scheduled, current.Status.CancelAtPeriodEnd);
        Assert.Equal(1, reads);
        Assert.Equal(1, snapshots);
    }

    private static BillingStatus PlayStatus(string state) =>
        state is "canceled" or "expired"
            ? new("example", "1", null, state, DateTimeOffset.UtcNow.AddSeconds(-1), false, "google_play")
            : new("example", "1", "paid", state, DateTimeOffset.UtcNow.AddMinutes(5), false, "google_play");

    private static async Task<BillingAiCreditSnapshot> Snapshot(string state, int attempt)
    {
        var credit = await new BillingAiCreditSnapshotService(
            new BillingAiCreditSnapshotSource(new NullBillingGateway()), TimeProvider.System)
            .ReadAsync("1", "meter", false, default);
        var plan = state is "active" or "trialing" ? "paid" : "free";
        return credit with { Entitlements = new BillingEntitlements("example", "1", plan, state,
            new Dictionary<string, object?> { ["attempt"] = attempt }) };
    }

    private static Task<BillingStatus> Free() =>
        Task.FromResult(new BillingStatus("example", "1", "free", "expired", null, false, null));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnmeteredOverviewIncludesOperatorCapabilitiesWithoutSyntheticCredits(bool enabled)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var gateway = new NullBillingGateway(new(enabled, false, 2, 1000));
        var controller = Controller(services, () => throw new InvalidOperationException(),
            snapshot: () => throw new InvalidOperationException("Unmetered access must not read a credit snapshot."),
            unmetered: gateway);

        var result = await controller.GetOverview(true, default);
        var response = Assert.IsType<BillingController.BillingOverviewResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.False(response.BillingEnabled);
        Assert.Equal("disabled", response.Status.SubscriptionStatus);
        Assert.True(response.Entitlements.GetBoolean("workspace_access"));
        Assert.Equal(enabled, response.Entitlements.GetBoolean("ai_assistant"));
        Assert.Equal(2, response.Entitlements.GetNumber("max_workspaces"));
        Assert.Empty(response.Plans);
        Assert.Null(response.UsageSummary);
        Assert.Null(response.AiCredits);
        Assert.NotNull(response.StorageUsage);
        Assert.IsType<BadRequestObjectResult>((await controller.GetUsageSummary(null, default)).Result);
        Assert.IsType<BadRequestObjectResult>((await controller.QuoteAiChatUsage(new([new("user", "hello")]), default)).Result);
    }

    private static BillingController Controller(IServiceProvider services, Func<Task<BillingStatus>> read,
        Action? profile = null, Exception? storageError = null, Func<Task<BillingAiCreditSnapshot>>? snapshot = null,
        Action<string, object?[]?>? observe = null, NullBillingGateway? unmetered = null)
    {
        var gateway = unmetered ?? Stub<IBillingGateway>(method => method switch
        {
            nameof(IBillingGateway.GetStatusAsync) => read(),
            nameof(IBillingGateway.GetPlansAsync) => Task.FromResult<IReadOnlyList<BillingPlan>>([]),
            "get_IsEnabled" => true,
            _ => throw new InvalidOperationException(method)
        }, observe);
        var profiles = Stub<IWorkspaceProvisioningService>(method =>
        {
            Assert.Equal(nameof(IWorkspaceProvisioningService.GetOrProvisionUserProfileIdAsync), method);
            profile?.Invoke();
            return Task.FromResult(1);
        });
        IBillingAiCreditSnapshotService credits = snapshot is null
            ? new BillingAiCreditSnapshotService(new BillingAiCreditSnapshotSource(new NullBillingGateway()), TimeProvider.System)
            : Stub<IBillingAiCreditSnapshotService>(_ => snapshot(), observe);
        var storage = Stub<IAttachmentStorageUsageService>(_ => storageError is null
            ? Task.FromResult(new AttachmentStorageUsageDto(0, 0, 0, 0, false, 0))
            : Task.FromException<AttachmentStorageUsageDto>(storageError), observe);
        return new BillingController(gateway, credits, profiles, null!, null!, storage, null!,
            Stub<IApiAbuseEventLogger>(_ => null), null!, NullLogger<BillingController>.Instance,
            Options.Create(new BillingUsageOptions()), Options.Create(new BillingOptions { Enabled = true }), null!)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };
    }

    private static T Stub<T>(Func<string, object?> call, Action<string, object?[]?>? observe = null) where T : class
    {
        var proxy = DispatchProxy.Create<T, TestProxy>();
        ((TestProxy)(object)proxy).Call = call;
        ((TestProxy)(object)proxy).Observe = observe;
        return proxy;
    }

    public class TestProxy : DispatchProxy
    {
        public Func<string, object?> Call { get; set; } = null!;
        public Action<string, object?[]?>? Observe { get; set; }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            Observe?.Invoke(method!.Name, args);
            return Call(method!.Name);
        }
    }
}
