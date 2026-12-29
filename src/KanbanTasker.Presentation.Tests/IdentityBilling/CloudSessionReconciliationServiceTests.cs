using System.Collections.ObjectModel;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class CloudSessionReconciliationServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplacementSessionDoesNotJoinOrReportSuccessForOldReconciliation(bool sameAccount)
    {
        var session = new FakeBackendSessionService(new AuthUserDto { Id = 7 });
        var workspace = new FakeWorkspaceSelectionService();
        var service = new CloudSessionReconciliationService(session, workspace, new FakeWorkspaceDataModeService());
        var old = service.ReconcileAsync();
        session.User = new AuthUserDto { Id = sameAccount ? 7 : 99 };
        session.AuthenticationGeneration++;
        var current = service.ReconcileAsync();
        Assert.Equal(2, workspace.InitializeCount);
        workspace.InitializeGate.SetResult(true);
        Assert.Equal(WorkspaceCatalogState.Unavailable, await old);
        Assert.Equal(WorkspaceCatalogState.Available, await current);
    }

    [Fact]
    public async Task ConcurrentReconciliation_IsSingleFlight()
    {
        var workspaceService = new FakeWorkspaceSelectionService();
        var service = new CloudSessionReconciliationService(
            new FakeBackendSessionService(new AuthUserDto { Id = 7 }),
            workspaceService,
            new FakeWorkspaceDataModeService());

        var first = service.ReconcileAsync();
        var second = service.ReconcileAsync();
        await workspaceService.InitializeStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(1, workspaceService.InitializeCount);
        workspaceService.InitializeGate.SetResult(true);
        Assert.Equal(WorkspaceCatalogState.Available, await first);
        Assert.Equal(WorkspaceCatalogState.Available, await second);
    }

    [Fact]
    public async Task MissingSession_RequiresSignInWithoutMutatingAccountOwnedWorkspaceState()
    {
        var workspaceService = new FakeWorkspaceSelectionService();
        var service = new CloudSessionReconciliationService(
            new FakeBackendSessionService(null),
            workspaceService,
            new FakeWorkspaceDataModeService());

        Assert.Equal(WorkspaceCatalogState.SignInRequired, await service.ReconcileAsync());
        Assert.Equal(WorkspaceCatalogState.SignInRequired, await service.ReconcileAsync());
        Assert.Equal(0, workspaceService.ClearCount);
        Assert.Equal(0, workspaceService.InitializeCount);
    }

    [Fact]
    public async Task ForcedReconciliation_RunsAfterAnExistingPassCompletes()
    {
        var workspaceService = new FakeWorkspaceSelectionService();
        var service = new CloudSessionReconciliationService(
            new FakeBackendSessionService(new AuthUserDto { Id = 7 }),
            workspaceService,
            new FakeWorkspaceDataModeService());

        var earlyPass = service.ReconcileAsync();
        await workspaceService.InitializeStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));
        var postBillingPass = service.ReconcileAsync(force: true);

        Assert.Equal(1, workspaceService.InitializeCount);
        workspaceService.InitializeGate.SetResult(true);

        Assert.Equal(WorkspaceCatalogState.Available, await earlyPass);
        Assert.Equal(WorkspaceCatalogState.Available, await postBillingPass);
        Assert.Equal(2, workspaceService.InitializeCount);
    }

    [Fact]
    public async Task RestrictedEnvironment_IsNotReportedAsAnOutage()
    {
        var workspaceService = new FakeWorkspaceSelectionService
        {
            IsEnvironmentAccessDenied = true
        };
        workspaceService.InitializeGate.SetResult(true);
        var service = new CloudSessionReconciliationService(
            new FakeBackendSessionService(new AuthUserDto { Id = 7 }),
            workspaceService,
            new FakeWorkspaceDataModeService());

        Assert.Equal(WorkspaceCatalogState.EnvironmentAccessDenied, await service.ReconcileAsync());
    }

    private sealed class FakeWorkspaceDataModeService : IWorkspaceDataModeService
    {
        public event EventHandler? ModeChanged { add { } remove { } }
        public WorkspaceDataMode CurrentMode => WorkspaceDataMode.Cloud;
        public bool IsCloudMode => true;
        public Task SetModeAsync(WorkspaceDataMode mode) => Task.CompletedTask;
        public string GetSelectedWorkspaceSettingKey() => "SelectedWorkspace";
    }

    private sealed class FakeWorkspaceSelectionService : IWorkspaceSelectionService
    {
        public event EventHandler? SelectedWorkspaceChanged { add { } remove { } }
        public ObservableCollection<WorkspaceDto> Workspaces { get; } = [];
        public WorkspaceDto? SelectedWorkspace => null;
        public int? CurrentWorkspaceId => null;
        public bool IsLoaded => true;
        public bool IsBusy => false;
        public bool IsSignInRequired { get; set; }
        public bool IsAccessEnded { get; set; }
        public bool IsEnvironmentAccessDenied { get; set; }
        public string StatusText { get; set; } = string.Empty;
        public string? LastOperationErrorCode => null;
        public int InitializeCount { get; private set; }
        public int ClearCount { get; private set; }
        public TaskCompletionSource<bool> InitializeStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> InitializeGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task InitializeAsync(bool force = false)
        {
            InitializeCount++;
            InitializeStarted.TrySetResult(true);
            await InitializeGate.Task;
        }

        public void ClearSessionState() => ClearCount++;
        public Task<IReadOnlyList<WorkspaceDto>> GetWorkspacesAsync(bool includeArchived) => Task.FromResult<IReadOnlyList<WorkspaceDto>>([]);
        public Task SelectWorkspaceAsync(WorkspaceDto? workspace) => Task.CompletedTask;
        public Task<WorkspaceDto?> CreateWorkspaceAsync(string name, string? description) => Task.FromResult<WorkspaceDto?>(null);
        public Task<WorkspaceDto?> UpdateWorkspaceAsync(int workspaceId, string name, string? description) => Task.FromResult<WorkspaceDto?>(null);
        public Task<bool> ArchiveWorkspaceAsync(int workspaceId) => Task.FromResult(false);
        public Task<WorkspaceDto?> RestoreWorkspaceAsync(int workspaceId) => Task.FromResult<WorkspaceDto?>(null);
        public Task<WorkspaceDto?> RenameSelectedWorkspaceAsync(string name, string? description) => Task.FromResult<WorkspaceDto?>(null);
        public Task<bool> ArchiveSelectedWorkspaceAsync() => Task.FromResult(false);
    }

    private sealed class FakeBackendSessionService(AuthUserDto? user) : IBackendSessionService
    {
        public AuthUserDto? User { get; set; } = user;
        public long AuthenticationGeneration { get; set; }
        public event EventHandler<BackendSessionChangedEventArgs>? SessionChanged { add { } remove { } }
        public AuthUserDto? GetRememberedUser() => User;
        public Task<AuthSessionDto> SignInWithMicrosoftAsync(string microsoftAccessToken, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AuthSessionDto> SignInWithAppleAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AuthSessionDto> SignInWithGoogleAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AuthSessionDto> CompleteAppleSignInAsync(string code, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AuthUserDto?> GetCurrentUserAsync(CancellationToken cancellationToken = default) => Task.FromResult(User);
        public Task<IdentityLinkResponseDto> LinkMicrosoftAsync(string microsoftAccessToken, CancellationToken cancellationToken = default, long? authenticationGeneration = null) => throw new NotSupportedException();
        public Task<IdentityLinkResponseDto> LinkAppleAsync(CancellationToken cancellationToken = default, long? authenticationGeneration = null) => throw new NotSupportedException();
        public Task<IdentityLinkResponseDto> LinkGoogleAsync(CancellationToken cancellationToken = default, long? authenticationGeneration = null) => throw new NotSupportedException();
        public Task<IdentityReauthorizationGrantDto> ReauthorizeIdentityUnlinkWithMicrosoftAsync(int identityId, string microsoftAccessToken, CancellationToken cancellationToken = default, long? authenticationGeneration = null) => throw new NotSupportedException();
        public Task<string> ReauthorizeIdentityUnlinkWithAppleAsync(int identityId, CancellationToken cancellationToken = default, long? authenticationGeneration = null) => throw new NotSupportedException();
        public Task<string> ReauthorizeIdentityUnlinkWithGoogleAsync(int identityId, CancellationToken cancellationToken = default, long? authenticationGeneration = null) => throw new NotSupportedException();
        public Task<BackendIdentityUnlinkResult> UnlinkIdentityAsync(int identityId, string reauthorizationGrant, CancellationToken cancellationToken = default, long? authenticationGeneration = null) => throw new NotSupportedException();
        public Task<AuthUserDto> UnlinkIdentityAsync(int identityId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AuthUserDto> UpdateBillingContactAsync(string email, CancellationToken cancellationToken = default, long? authenticationGeneration = null) => throw new NotSupportedException();
        public Task<AccountDeletionSummaryDto?> GetAccountDeletionSummaryAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AccountDeletionResultDto> DeleteAccountAsync(AccountDeletionRequestDto request, CancellationToken cancellationToken = default, long? authenticationGeneration = null) => throw new NotSupportedException();
        public Task SignOutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
