using System.Collections.Immutable;
using KanbanTasker.Application.DelegatedAccess;
using Xunit;

namespace KanbanTasker.Application.Tests.DelegatedAccess;

public sealed class DelegatedAuthorizationServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 29, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task PermittedWorkspaceUsesLiveGrantAndVerifiedEnvironment()
    {
        var reader = new GrantReader { Grant = Grant() };
        var environment = new EnvironmentPolicy();
        var service = CreateService(reader, environment);

        var result = await service.AuthorizeAsync(Context(), DelegatedScopes.Read, 11, CancellationToken.None);

        Assert.Same(reader.Grant, result);
        Assert.Equal(1, reader.Calls);
        Assert.Equal([7], environment.Profiles);
    }

    [Theory]
    [InlineData("subject")]
    [InlineData("client")]
    [InlineData("grant")]
    [InlineData("resource")]
    [InlineData("scope")]
    [InlineData("revoked")]
    [InlineData("account")]
    [InlineData("client-disabled")]
    [InlineData("expired")]
    [InlineData("inactive")]
    [InlineData("membership-lost")]
    [InlineData("missing")]
    public async Task ChangedAuthorityDeniesAccessWithoutEnvironmentSideEffects(string change)
    {
        var grant = Grant();
        var reader = new GrantReader
        {
            Grant = change switch
            {
                "subject" => grant with { UserProfileId = 8 },
                "client" => grant with { ClientId = "another-client" },
                "grant" => grant with { Id = "another-grant" },
                "resource" => grant with { Resource = "https://other.example/mcp" },
                "scope" => grant with { Scopes = ImmutableHashSet<string>.Empty },
                "revoked" => grant with { IsActive = false },
                "account" => grant with { IsAccountActive = false },
                "client-disabled" => grant with { IsClientActive = false },
                "expired" => grant with { AbsoluteExpiresAt = Now },
                "inactive" => grant with { InactivityExpiresAt = Now },
                "membership-lost" => grant with { AccessibleWorkspaceIds = ImmutableHashSet<int>.Empty },
                "missing" => null,
                _ => throw new ArgumentOutOfRangeException(nameof(change))
            }
        };
        var environment = new EnvironmentPolicy();
        var service = CreateService(reader, environment);

        await Assert.ThrowsAsync<DelegatedAccessDeniedException>(() =>
            service.AuthorizeAsync(Context(), DelegatedScopes.Read, 11, CancellationToken.None));

        Assert.Empty(environment.Profiles);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(12)]
    public async Task InvalidOrUngrantedWorkspaceIsDenied(int workspaceId)
    {
        var service = CreateService(new GrantReader { Grant = Grant() }, new EnvironmentPolicy());

        await Assert.ThrowsAsync<DelegatedAccessDeniedException>(() =>
            service.AuthorizeAsync(Context(), DelegatedScopes.Read, workspaceId, CancellationToken.None));
    }

    [Theory]
    [InlineData(DelegatedScopes.CreateTask)]
    [InlineData("kanban.admin")]
    [InlineData("KANBAN.READ")]
    public async Task UnsupportedOrUnconsentedScopeDoesNotReadTheGrant(string scope)
    {
        var reader = new GrantReader { Grant = Grant() };
        var service = CreateService(reader, new EnvironmentPolicy());

        await Assert.ThrowsAsync<DelegatedAccessDeniedException>(() =>
            service.AuthorizeAsync(Context(), scope, 11, CancellationToken.None));

        Assert.Equal(0, reader.Calls);
    }

    [Fact]
    public async Task RevocationIsObservedOnTheNextCallWithoutPositiveCaching()
    {
        var reader = new GrantReader { Grant = Grant() };
        var service = CreateService(reader, new EnvironmentPolicy());
        await service.AuthorizeAsync(Context(), DelegatedScopes.Read, 11, CancellationToken.None);

        reader.Grant = reader.Grant with { IsActive = false };

        await Assert.ThrowsAsync<DelegatedAccessDeniedException>(() =>
            service.AuthorizeAsync(Context(), DelegatedScopes.Read, 11, CancellationToken.None));

        Assert.Equal(2, reader.Calls);
    }

    [Fact]
    public async Task UnavailableAuthorityDoesNotFallBackToTokenScopes()
    {
        var service = CreateService(new GrantReader { Failure = new IOException("Store unavailable") }, new EnvironmentPolicy());

        await Assert.ThrowsAsync<IOException>(() =>
            service.AuthorizeAsync(Context(), DelegatedScopes.Read, 11, CancellationToken.None));
    }

    [Fact]
    public async Task RemovedInvitationOrEnvironmentEligibilityDeniesAccess()
    {
        var environment = new EnvironmentPolicy { Denied = true };
        var service = CreateService(new GrantReader { Grant = Grant() }, environment);

        await Assert.ThrowsAsync<DelegatedAccessDeniedException>(() =>
            service.AuthorizeAsync(Context(), DelegatedScopes.Read, 11, CancellationToken.None));

        Assert.Equal([7], environment.Profiles);
    }

    [Fact]
    public async Task CallerCancellationIsNotTranslatedToPermissionDenial()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var reader = new GrantReader { Grant = Grant() };
        var service = CreateService(reader, new EnvironmentPolicy());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.AuthorizeAsync(Context(), DelegatedScopes.Read, 11, cancellation.Token));

        Assert.Equal(0, reader.Calls);
    }

    [Fact]
    public void ContextCopiesScopesInsteadOfRetainingMutableRequestState()
    {
        var scopes = new List<string> { DelegatedScopes.Read };
        var context = new DelegatedExecutionContext(7, "editor", "grant", "https://api.example/mcp", scopes);

        scopes.Add(DelegatedScopes.CreateTask);

        Assert.Equal([DelegatedScopes.Read], context.Scopes);
    }

    private static DelegatedAuthorizationService CreateService(GrantReader reader, EnvironmentPolicy environment)
    {
        return new DelegatedAuthorizationService(reader, environment, new FixedTimeProvider());
    }

    private static DelegatedExecutionContext Context()
    {
        return new DelegatedExecutionContext(7, "editor", "grant", "https://api.example/mcp", [DelegatedScopes.Read]);
    }

    private static DelegatedGrantSnapshot Grant()
    {
        return new DelegatedGrantSnapshot(
            "grant", 7, "editor", "https://api.example/mcp",
            ImmutableHashSet.Create(StringComparer.Ordinal, DelegatedScopes.Read),
            ImmutableHashSet.Create(11),
            Now.AddDays(90), Now.AddDays(30),
            IsActive: true, IsAccountActive: true, IsClientActive: true);
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class GrantReader : IDelegatedGrantReader
    {
        public DelegatedGrantSnapshot? Grant { get; set; }
        public Exception? Failure { get; init; }
        public int Calls { get; private set; }

        public Task<DelegatedGrantSnapshot?> ReadAsync(string grantId, CancellationToken cancellationToken)
        {
            Calls++;

            return Failure is null
                ? Task.FromResult(Grant)
                : Task.FromException<DelegatedGrantSnapshot?>(Failure);
        }
    }

    private sealed class EnvironmentPolicy : IDelegatedEnvironmentPolicy
    {
        public bool Denied { get; init; }
        public List<int> Profiles { get; } = [];

        public Task EnsureAllowedAsync(int userProfileId, CancellationToken cancellationToken)
        {
            Profiles.Add(userProfileId);

            return Denied
                ? Task.FromException(new DelegatedAccessDeniedException())
                : Task.CompletedTask;
        }
    }
}
