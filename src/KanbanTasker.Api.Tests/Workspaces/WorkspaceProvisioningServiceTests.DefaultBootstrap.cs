using KanbanTasker.Api.Billing;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Identity;
using KanbanTasker.DataAccess.Repositories.Ef;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace KanbanTasker.Api.Tests;

public sealed partial class WorkspaceProvisioningServiceTests
{
    [Fact]
    public async Task DefaultBootstrap_CommitsProfileBeforeRealSeparateDatabaseBillingAccessAuthorityRead()
    {
        using var factory = new TestDbFactory();
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var authority = new EfBillingCacheGenerationRepository(factory);
        var cache = new BillingAccountReadCache(new BillingReadCache(memory), authority, NullLogger.Instance);
        var accessReads = 0;
        var policyChecks = 0;
        var gate = RestoreGate((method, args) =>
        {
            var account = Assert.IsType<string>(args![0]);
            if (method == nameof(IBillingFeatureGate.EnsureWorkspaceAccessAllowedAsync))
            {
                accessReads++;
                return cache.ReadAsync(account, "bootstrap-access", TimeSpan.FromSeconds(30),
                    () => Task.FromResult(true), default);
            }

            Assert.Equal(nameof(IBillingFeatureGate.GetWorkspaceCreationPolicyAsync), method);
            policyChecks++;
            return cache.ReadAsync(account, "bootstrap-policy", TimeSpan.FromSeconds(30),
                () => Task.FromResult(new WorkspaceCreationPolicy(1)), default,
                forceRefresh: true, refreshInvalidationPrefix: "usage");
        });
        var service = CreateService(factory,
            new CurrentUser("microsoft", "default-visibility", "Test", "test@example.test"),
            new RecordingUserActivityTracker(), RealOutbox(factory), billing: gate);

        var workspace = await service.EnsureDefaultWorkspaceAsync();

        Assert.Equal(1, accessReads);
        Assert.Equal(1, policyChecks);
        Assert.Equal("Default Workspace", workspace.Name);
        await using var verify = factory.CreateDbContext();
        var profile = await verify.UserProfiles.SingleAsync();
        Assert.NotNull(await authority.ReadStampAsync(profile.Id, default));
        Assert.Equal(1, await verify.WorkspaceMembers.CountAsync());
        Assert.Equal(1, await verify.TransactionalEmailOutboxMessages.CountAsync());
    }

    [Fact]
    public async Task DefaultBootstrap_RepeatedEnsureChecksAccessAndReusesExistingWorkspace()
    {
        using var factory = new TestDbFactory();
        var trace = new List<string>();
        var gate = RestoreGate((method, _) =>
        {
            trace.Add(method);
            if (method == nameof(IBillingFeatureGate.EnsureWorkspaceAccessAllowedAsync)) return Task.CompletedTask;
            Assert.Equal(nameof(IBillingFeatureGate.GetWorkspaceCreationPolicyAsync), method);
            return Task.FromResult(new WorkspaceCreationPolicy(1));
        });
        var service = CreateService(factory,
            new CurrentUser("microsoft", "default-policy", "Test", "test@example.test"),
            new RecordingUserActivityTracker(), billing: gate);

        var first = await service.EnsureDefaultWorkspaceAsync();
        var second = await service.EnsureDefaultWorkspaceAsync();

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(new[] { nameof(IBillingFeatureGate.EnsureWorkspaceAccessAllowedAsync),
            nameof(IBillingFeatureGate.GetWorkspaceCreationPolicyAsync),
            nameof(IBillingFeatureGate.EnsureWorkspaceAccessAllowedAsync) }, trace);
        await using var verify = factory.CreateDbContext();
        Assert.Equal("Default Workspace", (await verify.Workspaces.SingleAsync()).Name);
        Assert.Equal(1, await verify.WorkspaceMembers.CountAsync());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DefaultBootstrap_DeniedAccessCannotReadOrCreateWorkspace(bool existing, bool unavailable)
    {
        using var factory = new TestDbFactory();
        int? profile = null;
        if (existing) profile = (await SeedWorkspaceAsync(factory, DateTimeOffset.UtcNow)).UserProfileId;
        var expected = new BillingFeatureDeniedException("workspace_access", "Synthetic denial", unavailable ? "unavailable" : "required");
        var gate = RestoreGate((method, _) =>
        {
            Assert.Equal(nameof(IBillingFeatureGate.EnsureWorkspaceAccessAllowedAsync), method);
            throw expected;
        });
        var current = existing
            ? new CurrentUser("kanban", "profile:1", "Test", "test@example.test", profile)
            : new CurrentUser("microsoft", "default-access-denied", "Test", "test@example.test");
        var service = CreateService(factory, current, new RecordingUserActivityTracker(), RealOutbox(factory), billing: gate);

        var failure = await Assert.ThrowsAsync<BillingFeatureDeniedException>(() => service.EnsureDefaultWorkspaceAsync());

        Assert.Same(expected, failure);
        await using var verify = factory.CreateDbContext();
        Assert.Equal(1, await verify.UserProfiles.CountAsync());
        Assert.Equal(existing ? 1 : 0, await verify.Workspaces.CountAsync());
        Assert.Equal(existing ? 1 : 0, await verify.WorkspaceMembers.CountAsync());
        Assert.Equal(existing ? 0 : 1, await verify.TransactionalEmailOutboxMessages.CountAsync());
        if (existing) Assert.Equal("Existing Workspace", (await verify.Workspaces.SingleAsync()).Name);
    }

    [Fact]
    public async Task DefaultBootstrap_DeniedCreationKeepsCommittedProfileAndWelcomeWithoutWorkspace()
    {
        using var factory = new TestDbFactory();
        var gate = RestoreGate((method, _) => method == nameof(IBillingFeatureGate.EnsureWorkspaceAccessAllowedAsync)
            ? Task.CompletedTask : Task.FromResult(new WorkspaceCreationPolicy(0)));
        var service = CreateService(factory,
            new CurrentUser("microsoft", "default-create-denied", "Test", "test@example.test"),
            new RecordingUserActivityTracker(), RealOutbox(factory), billing: gate);

        await Assert.ThrowsAsync<BillingFeatureDeniedException>(() => service.EnsureDefaultWorkspaceAsync());

        await using var verify = factory.CreateDbContext();
        Assert.Equal(1, await verify.UserProfiles.CountAsync());
        Assert.Equal(1, await verify.TransactionalEmailOutboxMessages.CountAsync());
        Assert.Empty(await verify.Workspaces.ToListAsync());
        Assert.Empty(await verify.WorkspaceMembers.ToListAsync());
    }

    [Fact]
    public async Task DefaultBootstrap_ExistingMembershipEnforcesAccessWithoutCreationPolicy()
    {
        using var factory = new TestDbFactory();
        var (workspace, profile) = await SeedWorkspaceAsync(factory, DateTimeOffset.UtcNow);
        var checks = 0;
        var gate = RestoreGate((method, _) =>
        {
            Assert.Equal(nameof(IBillingFeatureGate.EnsureWorkspaceAccessAllowedAsync), method);
            checks++;
            return Task.CompletedTask;
        });
        var service = CreateService(factory,
            new CurrentUser("kanban", "profile:1", "Test", "test@example.test", profile),
            new RecordingUserActivityTracker(), billing: gate);

        var result = await service.EnsureDefaultWorkspaceAsync();

        Assert.Equal(workspace, result.Id);
        Assert.Equal(1, checks);
    }

    [Fact]
    public async Task LegacyGetOrCreateDefault_DoesNotEnterNewBillingPolicyPath()
    {
        using var factory = new TestDbFactory();
        var gate = RestoreGate((_, _) => throw new InvalidOperationException("Legacy behavior must stay unchanged."));
        var service = CreateService(factory,
            new CurrentUser("microsoft", "legacy-default", "Test", "test@example.test"),
            new RecordingUserActivityTracker(), RealOutbox(factory), billing: gate);

        var session = await service.GetOrCreateDefaultWorkspaceAsync();

        Assert.Equal("Default Workspace", session.WorkspaceName);
        await using var verify = factory.CreateDbContext();
        Assert.Equal(1, await verify.UserProfiles.CountAsync());
        Assert.Equal(1, await verify.Workspaces.CountAsync());
        Assert.Equal(1, await verify.TransactionalEmailOutboxMessages.CountAsync());
    }
}
