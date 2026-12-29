using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class AccountPlanViewModelIdentityOperationTests
{
    [Fact]
    public async Task NoDeletionToRecoverLeavesTheAccountPageSilent()
    {
        var service = new DeletionUiService
        {
            Result = Task.FromResult<AccountDeletionOperationDto?>(null)
        };
        var model = CreateViewModel(new FakeBackendSessionService(), deletion: service);
        ApplyCurrentUser(model, new() { Id = 7 });

        await model.CheckAccountDeletionCommand.ExecuteAsync(null);

        Assert.False(model.ShowAccountDeletionRecovery);
        Assert.False(model.HasPendingAccountDeletion);
        Assert.Empty(model.AccountDeletionRecoveryMessage);
        Assert.NotNull(model.CurrentUser);
        Assert.Equal(1, service.Recoveries);
        Assert.Equal(0, service.Completions);
    }

    [Fact]
    public async Task PendingDeletionShowsRecoveryAndHonorsCooldownWithoutRepeatedRequests()
    {
        var backend = new FakeBackendSessionService();
        var service = new DeletionUiService();
        var model = CreateViewModel(backend, deletion: service);
        ApplyCurrentUser(model, new() { Id = 7 });
        await model.CheckAccountDeletionCommand.ExecuteAsync(null);
        Assert.True(model.HasPendingAccountDeletion);
        Assert.False(model.CanDeleteCloudAccount);
        Assert.Contains("processing", model.AccountDeletionRecoveryMessage);
        await model.CheckAccountDeletionCommand.ExecuteAsync(null);
        Assert.Equal(1, service.Recoveries);
        Assert.Contains("Check again after", model.AccountDeletionRecoveryMessage);
        Assert.Equal(0, service.Completions);
    }

    [Fact]
    public async Task DelayedDeletionResultCannotPopulateReplacementAuthentication()
    {
        var backend = new FakeBackendSessionService();
        var pending = new TaskCompletionSource<AccountDeletionOperationDto?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new DeletionUiService { Result = pending.Task };
        var model = CreateViewModel(backend, deletion: service);
        ApplyCurrentUser(model, new() { Id = 7 });
        var check = model.CheckAccountDeletionCommand.ExecuteAsync(null);
        backend.AuthenticationGeneration++;
        pending.SetResult(new("completed", true, null, 0, "synthetic", "operation"));
        await check;
        Assert.False(model.ShowAccountDeletionRecovery);
        Assert.Equal(0, service.Completions);
    }

    [Fact]
    public async Task ManualAttentionDoesNotAutomaticallyRepeatDeletionOrClearUser()
    {
        var service = new DeletionUiService { Result = Task.FromResult<AccountDeletionOperationDto?>(
            new("reconciliation_required", false, "uncertain", 0, null, "operation")) };
        var model = CreateViewModel(new FakeBackendSessionService(), deletion: service);
        ApplyCurrentUser(model, new() { Id = 7 });
        await model.CheckAccountDeletionCommand.ExecuteAsync(null);
        Assert.Contains("support review", model.AccountDeletionRecoveryMessage);
        Assert.NotNull(model.CurrentUser);
        Assert.Equal(0, service.Completions);
        Assert.False(model.CanDeleteCloudAccount);
    }

    [Fact]
    public async Task CompletedDeletionClearsRecoveryAfterCleanupAndStaysClearForNextAccount()
    {
        var service = new DeletionUiService { Result = Task.FromResult<AccountDeletionOperationDto?>(
            new("completed", true, null, 0, null, "operation")) };
        var mode = new FakeDataMode();
        var model = CreateViewModel(new FakeBackendSessionService(), dataMode: mode, deletion: service);
        ApplyCurrentUser(model, new() { Id = 7 });

        await model.CheckAccountDeletionCommand.ExecuteAsync(null);

        Assert.Equal(1, service.Completions);
        Assert.Equal(1, service.CleanupAcknowledgments);
        Assert.Null(model.CurrentUser);
        Assert.False(mode.IsCloudMode);
        Assert.False(model.ShowAccountDeletionRecovery);
        Assert.False(model.ShowDeletionBlockingDialog);
        Assert.Empty(model.AccountDeletionRecoveryMessage);
        ApplyCurrentUser(model, new() { Id = 8 });
        Assert.False(model.ShowAccountDeletionRecovery);
        Assert.False(model.HasPendingAccountDeletion);
    }

    [Fact]
    public async Task SignedOutLocalModeWithoutRecoveryStaysSilent()
    {
        var service = new DeletionUiService { Owner = null };
        var model = CreateViewModel(new FakeBackendSessionService(), deletion: service);
        await model.CheckAccountDeletionCommand.ExecuteAsync(null);
        Assert.False(model.ShowAccountDeletionRecovery);
        Assert.False(model.ShowDeletionBlockingDialog);
        Assert.Equal(0, service.Recoveries);
    }

    [Fact]
    public async Task SignedOutCompletionReceiptFinishesCleanupWithoutLeavingAStatusCard()
    {
        var service = new DeletionUiService { SavedRecovery = true,
            Result = Task.FromResult<AccountDeletionOperationDto?>(new("completed", true, null, 0, null, "operation")) };
        var model = CreateViewModel(new FakeBackendSessionService(), deletion: service);
        await model.CheckAccountDeletionCommand.ExecuteAsync(null);
        Assert.Equal(1, service.CleanupAcknowledgments);
        Assert.False(model.ShowAccountDeletionRecovery);
        Assert.False(model.ShowDeletionBlockingDialog);
        Assert.Null(model.CurrentUser);
    }

    [Fact]
    public async Task UnfinishedReceiptRemainsRecoverableButDoesNotFollowAnotherAccount()
    {
        var service = new DeletionUiService { SavedRecovery = true };
        var model = CreateViewModel(new FakeBackendSessionService(), deletion: service);
        await model.CheckAccountDeletionCommand.ExecuteAsync(null);
        Assert.True(model.HasPendingAccountDeletion);
        Assert.True(model.ShowAccountDeletionRecovery);
        Assert.Equal(0, service.CleanupAcknowledgments);
        ApplyCurrentUser(model, new() { Id = 8 });
        Assert.False(model.HasPendingAccountDeletion);
        Assert.False(model.ShowAccountDeletionRecovery);
        Assert.Equal(0, service.CleanupAcknowledgments);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedStatusReadOnlyShowsRecoveryWhenADeletionIsKnown(bool savedRecovery)
    {
        var service = new DeletionUiService { SavedRecovery = savedRecovery,
            Result = Task.FromException<AccountDeletionOperationDto?>(new HttpRequestException("Offline")) };
        var model = CreateViewModel(new FakeBackendSessionService(), deletion: service);
        ApplyCurrentUser(model, new() { Id = 7 });
        await model.CheckAccountDeletionCommand.ExecuteAsync(null);
        Assert.Equal(savedRecovery, model.ShowAccountDeletionRecovery);
        Assert.Equal(0, service.Completions);
    }

    [Fact]
    public async Task InterruptedLocalCleanupRetainsRecoveryUntilItSucceeds()
    {
        var service = new DeletionUiService { CleanupFailure = true,
            Result = Task.FromResult<AccountDeletionOperationDto?>(new("completed", true, null, 0, null, "operation")) };
        var model = CreateViewModel(new FakeBackendSessionService(), deletion: service);
        await model.CheckAccountDeletionCommand.ExecuteAsync(null);
        Assert.True(model.ShowAccountDeletionRecovery);
        service.CleanupFailure = false;
        await model.CheckAccountDeletionCommand.ExecuteAsync(null);
        Assert.False(model.ShowAccountDeletionRecovery);
        Assert.Empty(model.AccountDeletionRecoveryMessage);
    }

    private sealed class DeletionUiService : IClientAccountDeletionService
    {
        public int Recoveries;
        public int Completions;
        public int CleanupAcknowledgments;
        public bool CleanupFailure;
        public bool SavedRecovery { get; init; }
        public ClientAccountDeletionOwner? Owner { get; init; } = new(7, 0);
        public Task<AccountDeletionOperationDto?> Result { get; init; } = Task.FromResult<AccountDeletionOperationDto?>(
            new("pending", false, null, 30, "synthetic", "operation"));
        public ClientAccountDeletionOwner? GetRecoveryOwner() => Owner;
        public bool HasSavedRecovery(ClientAccountDeletionOwner owner) => SavedRecovery;
        public Task<bool> IsSupportedAsync(ClientAccountDeletionOwner owner, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<AccountDeletionOperationDto?> RecoverAsync(ClientAccountDeletionOwner owner, CancellationToken cancellationToken)
        { Recoveries++; return Result; }
        public Task<AccountDeletionOperationDto> BeginAsync(ClientAccountDeletionOwner owner, AccountDeletionRequestDto request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Recovery must not start a new deletion.");
        public Task<AccountDeletionOperationDto> ReauthorizeAsync(ClientAccountDeletionOwner owner, string appleGrant, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public void CompleteLocalRecovery(ClientAccountDeletionOwner owner, string operationId) => Completions++;
        public void AcknowledgeLocalCleanup(ClientAccountDeletionOwner owner, string operationId)
        {
            if (CleanupFailure) throw new IOException("Synthetic cleanup failure");
            CleanupAcknowledgments++;
        }
    }
}
