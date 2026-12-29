using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Identity;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.DataAccess.Repositories.Ef;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Api.Tests;

public sealed partial class WorkspaceProvisioningServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OverlappingCreatesAllowBillingRefreshAndEnforceOneWorkspace(bool defaults)
    {
        using var factory = new TestDbFactory();
        await VerifyOverlappingCreatesAsync(factory, defaults);
    }

    private static async Task VerifyOverlappingCreatesAsync(IDbContextFactory<KanbanDbContext> factory, bool defaults)
    {
        var authority = new EfBillingCacheGenerationRepository(factory);
        var reachedPolicy = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePolicy = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callCount = 0;
        var gate = RestoreGate((method, args) =>
        {
            if (method == nameof(IBillingFeatureGate.EnsureWorkspaceAccessAllowedAsync)) return Task.CompletedTask;
            Assert.Equal(nameof(IBillingFeatureGate.GetWorkspaceCreationPolicyAsync), method);
            return PolicyAsync(int.Parse((string)args![0]!));
        });

        async Task<WorkspaceCreationPolicy> PolicyAsync(int account)
        {
            if (Interlocked.Increment(ref callCount) == 1)
            {
                reachedPolicy.SetResult();
                await releasePolicy.Task.WaitAsync(TimeSpan.FromSeconds(30));
            }
            // Same separate-connection profile lock used by a forced Billing overview refresh.
            await authority.InvalidateUsageAsync(account, default);
            return new WorkspaceCreationPolicy(1);
        }

        var service = CreateService(factory, new CurrentUser("microsoft", "race", "Test", "test@example.test"),
            new RecordingUserActivityTracker(), RealOutbox(factory), billing: gate);
        Task<WorkspaceDto> Create() => defaults ? service.EnsureDefaultWorkspaceAsync()
            : service.CreateWorkspaceAsync(new() { Name = "Named" });

        var first = Create();
        await reachedPolicy.Task.WaitAsync(TimeSpan.FromSeconds(30));
        WorkspaceDto winner;
        try
        {
            winner = await Create();
        }
        finally
        {
            releasePolicy.TrySetResult();
        }

        if (defaults)
            Assert.Equal(winner.Id, (await first).Id);
        else
            Assert.Equal("max_workspaces", (await Assert.ThrowsAsync<BillingFeatureDeniedException>(() => first)).FeatureKey);

        await using var db = factory.CreateDbContext();
        Assert.Equal(winner.Id, (await db.Workspaces.SingleAsync()).Id);
        Assert.Equal(winner.Id, (await db.WorkspaceMembers.SingleAsync()).WorkspaceId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BillingChangeDuringPolicyLookupCannotAuthorizeStaleCreation(bool defaults)
    {
        using var factory = new TestDbFactory();
        var authority = new EfBillingCacheGenerationRepository(factory);
        var gate = RestoreGate((method, args) => method == nameof(IBillingFeatureGate.EnsureWorkspaceAccessAllowedAsync)
            ? Task.CompletedTask : ChangePlanAsync(int.Parse((string)args![0]!)));

        async Task<WorkspaceCreationPolicy> ChangePlanAsync(int profile)
        {
            var mutation = await authority.BeginMutationAsync(profile, BillingCacheMutationKind.Checkout, default);
            await authority.CompleteMutationAsync(profile, mutation, default);
            return WorkspaceCreationPolicy.Unlimited;
        }

        var service = CreateService(factory, new CurrentUser("microsoft", "race", "Test", "test@example.test"),
            new RecordingUserActivityTracker(), RealOutbox(factory), billing: gate);
        var error = await Assert.ThrowsAsync<BillingFeatureDeniedException>(() => defaults
            ? service.EnsureDefaultWorkspaceAsync() : service.CreateWorkspaceAsync(new() { Name = "Rejected" }));
        Assert.Equal("unavailable", error.BillingState);
        await using var db = factory.CreateDbContext();
        Assert.Empty(await db.Workspaces.ToListAsync());
        Assert.Empty(await db.WorkspaceMembers.ToListAsync());
    }
}
