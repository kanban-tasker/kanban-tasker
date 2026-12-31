using KanbanTasker.Application.Billing;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Application.Tests.Billing;

public sealed class BillingFeatureGateTests
{
    [Fact]
    public async Task EnsureMicrosoftTodoAllowedAsync_DeniesWhenEntitlementIsFalse()
    {
        var gate = CreateGate(new Dictionary<string, object?>
        {
            ["integrations.microsoft_todo"] = false
        });

        var exception = await Assert.ThrowsAsync<BillingFeatureDeniedException>(() =>
            gate.EnsureMicrosoftTodoAllowedAsync("account-1"));

        Assert.Equal("integrations.microsoft_todo", exception.FeatureKey);
        Assert.Contains("Personal plan", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task EnsureMicrosoftTodoAllowedAsync_AllowsWhenEntitlementIsTrue()
    {
        var gate = CreateGate(new Dictionary<string, object?>
        {
            ["integrations.microsoft_todo"] = true
        });

        var error = await Record.ExceptionAsync(() => gate.EnsureMicrosoftTodoAllowedAsync("account-1"));
        Assert.Null(error);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("null")]
    [InlineData("false")]
    public async Task EnsureWorkspaceImportAllowedAsync_DeniesAttachmentsUnlessExplicitlyEnabled(string state)
    {
        var features = new Dictionary<string, object?>();
        if (state != "missing") features["attachments.enabled"] = state == "null" ? null : false;
        var gate = CreateGate(features);

        var exception = await Assert.ThrowsAsync<BillingFeatureDeniedException>(() =>
            gate.EnsureWorkspaceImportAllowedAsync(
                "account-1",
                currentWorkspaceCount: 0,
                currentBoardCount: 0,
                currentTaskCount: 0,
                currentListCount: 0,
                currentListItemCount: 0,
                incomingWorkspaceCount: 1,
                incomingBoardCount: 1,
                incomingTaskCount: 10,
                incomingListCount: 0,
                incomingListItemCount: 0,
                incomingAttachmentCount: 1));

        Assert.Equal("attachments.enabled", exception.FeatureKey);
        Assert.Contains("Personal plan", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task EnsureWorkspaceImportAllowedAsync_DeniesWhenIncomingWorkspaceExceedsFreeLimits()
    {
        var gate = CreateGate(new Dictionary<string, object?>
        {
            ["max_workspaces"] = 1,
            ["max_boards"] = 1,
            ["max_tasks"] = 25,
            ["max_lists"] = 3,
            ["max_list_items"] = 30,
            ["attachments.enabled"] = false
        });

        var workspaceException = await Assert.ThrowsAsync<BillingFeatureDeniedException>(() =>
            gate.EnsureWorkspaceImportAllowedAsync(
                "account-1",
                currentWorkspaceCount: 1,
                currentBoardCount: 0,
                currentTaskCount: 0,
                currentListCount: 0,
                currentListItemCount: 0,
                incomingWorkspaceCount: 1,
                incomingBoardCount: 0,
                incomingTaskCount: 0,
                incomingListCount: 0,
                incomingListItemCount: 0,
                incomingAttachmentCount: 0));
        Assert.Equal("max_workspaces", workspaceException.FeatureKey);

        var boardException = await Assert.ThrowsAsync<BillingFeatureDeniedException>(() =>
            gate.EnsureWorkspaceImportAllowedAsync(
                "account-1",
                currentWorkspaceCount: 0,
                currentBoardCount: 1,
                currentTaskCount: 0,
                currentListCount: 0,
                currentListItemCount: 0,
                incomingWorkspaceCount: 1,
                incomingBoardCount: 1,
                incomingTaskCount: 0,
                incomingListCount: 0,
                incomingListItemCount: 0,
                incomingAttachmentCount: 0));
        Assert.Equal("max_boards", boardException.FeatureKey);

        var taskException = await Assert.ThrowsAsync<BillingFeatureDeniedException>(() =>
            gate.EnsureWorkspaceImportAllowedAsync(
                "account-1",
                currentWorkspaceCount: 0,
                currentBoardCount: 0,
                currentTaskCount: 20,
                currentListCount: 0,
                currentListItemCount: 0,
                incomingWorkspaceCount: 1,
                incomingBoardCount: 1,
                incomingTaskCount: 6,
                incomingListCount: 0,
                incomingListItemCount: 0,
                incomingAttachmentCount: 0));
        Assert.Equal("max_tasks", taskException.FeatureKey);

        var listException = await Assert.ThrowsAsync<BillingFeatureDeniedException>(() =>
            gate.EnsureWorkspaceImportAllowedAsync(
                "account-1",
                currentWorkspaceCount: 0,
                currentBoardCount: 0,
                currentTaskCount: 0,
                currentListCount: 2,
                currentListItemCount: 0,
                incomingWorkspaceCount: 1,
                incomingBoardCount: 1,
                incomingTaskCount: 0,
                incomingListCount: 2,
                incomingListItemCount: 0,
                incomingAttachmentCount: 0));
        Assert.Equal("max_lists", listException.FeatureKey);

        var listItemException = await Assert.ThrowsAsync<BillingFeatureDeniedException>(() =>
            gate.EnsureWorkspaceImportAllowedAsync(
                "account-1",
                currentWorkspaceCount: 0,
                currentBoardCount: 0,
                currentTaskCount: 0,
                currentListCount: 0,
                currentListItemCount: 20,
                incomingWorkspaceCount: 1,
                incomingBoardCount: 1,
                incomingTaskCount: 0,
                incomingListCount: 1,
                incomingListItemCount: 11,
                incomingAttachmentCount: 0));
        Assert.Equal("max_list_items", listItemException.FeatureKey);
    }

    [Fact]
    public async Task EnsureWorkspaceImportAllowedAsync_AllowsWorkspaceWithinFreeLimits()
    {
        var gate = CreateGate(new Dictionary<string, object?>
        {
            ["max_workspaces"] = 1,
            ["max_boards"] = 1,
            ["max_tasks"] = 25,
            ["max_lists"] = 3,
            ["max_list_items"] = 30,
            ["attachments.enabled"] = false
        });

        var error = await Record.ExceptionAsync(() => gate.EnsureWorkspaceImportAllowedAsync(
            "account-1",
            currentWorkspaceCount: 0,
            currentBoardCount: 0,
            currentTaskCount: 0,
            currentListCount: 0,
            currentListItemCount: 0,
            incomingWorkspaceCount: 1,
            incomingBoardCount: 1,
            incomingTaskCount: 25,
            incomingListCount: 3,
            incomingListItemCount: 30,
            incomingAttachmentCount: 0));
        Assert.Null(error);
    }

    [Fact]
    public async Task ListCreationLimits_DenyAtFreeLimits()
    {
        var gate = CreateGate(new Dictionary<string, object?>
        {
            ["max_lists"] = 3,
            ["max_list_items"] = 30
        });

        await gate.EnsureListCreationAllowedAsync("account-1", currentListCount: 2);
        await gate.EnsureListItemCreationAllowedAsync("account-1", currentListItemCount: 29);

        var listException = await Assert.ThrowsAsync<BillingFeatureDeniedException>(() =>
            gate.EnsureListCreationAllowedAsync("account-1", currentListCount: 3));
        Assert.Equal("max_lists", listException.FeatureKey);

        var itemException = await Assert.ThrowsAsync<BillingFeatureDeniedException>(() =>
            gate.EnsureListItemCreationAllowedAsync("account-1", currentListItemCount: 30));
        Assert.Equal("max_list_items", itemException.FeatureKey);
    }

    [Fact]
    public async Task EnsureWorkspaceCreationAllowedAsync_DeniesWhenWorkspaceLimitReached()
    {
        var gate = CreateGate(new Dictionary<string, object?>
        {
            ["max_workspaces"] = 1
        });

        var exception = await Assert.ThrowsAsync<BillingFeatureDeniedException>(() =>
            gate.EnsureWorkspaceCreationAllowedAsync("account-1", currentWorkspaceCount: 1));

        Assert.Equal("max_workspaces", exception.FeatureKey);
        Assert.Contains("workspace limit", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task EnsureBoardCreationAllowedAsync_DeniesWhenBoardLimitReached()
    {
        var gate = CreateGate(new Dictionary<string, object?>
        {
            ["max_boards"] = 1
        });

        var exception = await Assert.ThrowsAsync<BillingFeatureDeniedException>(() =>
            gate.EnsureBoardCreationAllowedAsync("account-1", currentBoardCount: 1));

        Assert.Equal("max_boards", exception.FeatureKey);
        Assert.Contains("board limit", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExpandedFreeImport_AllowsThreeBoardsSeventyFiveSharedTasks_RejectsOnlyIncreasingOverages()
    {
        var gate = CreateGate(new Dictionary<string, object?>
        {
            ["max_workspaces"] = 1, ["max_boards"] = 3, ["max_tasks"] = 75,
            ["max_lists"] = 3, ["max_list_items"] = 30, ["attachments.enabled"] = false
        });
        await gate.EnsureWorkspaceImportAllowedAsync("account-1", 0, 0, 0, 0, 0, 1, 3, 75, 3, 30, 0);
        var error = await Assert.ThrowsAsync<BillingFeatureDeniedException>(() =>
            gate.EnsureWorkspaceImportAllowedAsync("account-1", 1, 3, 75, 3, 30, 0, 0, 1, 0, 0, 0));
        Assert.Equal("max_tasks", error.FeatureKey);
        // An archived-only import consumes no active capacity and must not hide or delete existing over-limit data.
        await gate.EnsureWorkspaceImportAllowedAsync("account-1", 2, 4, 76, 4, 31, 0, 0, 0, 0, 0, 0);
    }

    [Fact]
    public async Task GetAttachmentStoragePolicyAsync_PreservesUnavailableCauseForTransportMapping()
    {
        var failure = new IOException("Disposable upstream failure");
        var gate = new BillingFeatureGate(new FixedBillingGateway(
            new BillingEntitlements("kanban_tasker", "account-1", "free", "none", new Dictionary<string, object?>()),
            failure));

        var denied = await Assert.ThrowsAsync<BillingFeatureDeniedException>(() =>
            gate.GetAttachmentStoragePolicyAsync("account-1"));

        Assert.Equal("unavailable", denied.BillingState);
        Assert.Same(failure, denied.InnerException);
    }

    [Fact]
    public async Task GetAttachmentStoragePolicyAsync_DoesNotWrapCancellation()
    {
        var cancellation = new OperationCanceledException();
        var gate = new BillingFeatureGate(new FixedBillingGateway(
            new BillingEntitlements("kanban_tasker", "account-1", "free", "none", new Dictionary<string, object?>()),
            cancellation));

        var actual = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            gate.GetAttachmentStoragePolicyAsync("account-1"));

        Assert.Same(cancellation, actual);
    }

    [Fact]
    public async Task Denied_workspace_access_blocks_creation_and_import_even_below_capacity()
    {
        var gate = CreateGate(new Dictionary<string, object?>
        {
            ["workspace_access"] = false,
            ["max_workspaces"] = 3
        });
        var manual = await Assert.ThrowsAsync<BillingFeatureDeniedException>(() =>
            gate.EnsureWorkspaceCreationAllowedAsync("account-1", 0));
        var import = await Assert.ThrowsAsync<BillingFeatureDeniedException>(() =>
            gate.EnsureWorkspaceImportAllowedAsync("account-1", 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0));
        Assert.Equal("workspace_access", manual.FeatureKey);
        Assert.Equal("workspace_access", import.FeatureKey);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CatalogChoiceOnlyChangesDenialText(bool managed)
    {
        // A self-hosted product may even reuse the hosted product code.
        var access = new BillingEntitlements("kanban_tasker", "account-1", "free", "none",
            new Dictionary<string, object?> { ["workspace_access"] = true, ["max_lists"] = 1, ["max_list_items"] = 2 });
        var gate = new BillingFeatureGate(new FixedBillingGateway(access) { UsesManagedCatalog = managed });
        async Task Check(string feature, Func<Task> action)
        {
            var error = await Assert.ThrowsAsync<BillingFeatureDeniedException>(action);
            Assert.Equal(feature, error.FeatureKey);
            Assert.Equal(managed, error.Message.Contains("Personal plan", StringComparison.Ordinal));
            if (!managed) Assert.DoesNotContain("Free Cloud", error.Message);
        }

        await Check("max_lists", () => gate.EnsureListCreationAllowedAsync("account-1", 1));
        await Check("max_list_items", () => gate.EnsureListItemCreationAllowedAsync("account-1", 2));
        await Check("integrations.microsoft_todo", () => gate.EnsureMicrosoftTodoAllowedAsync("account-1"));
        await Check("max_lists", () => gate.EnsureWorkspaceImportAllowedAsync("account-1", 0, 0, 0, 1, 0, 1, 0, 0, 1, 0, 0));
        await Check("attachments.enabled", () => gate.EnsureWorkspaceImportAllowedAsync("account-1", 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1));
    }

    private static BillingFeatureGate CreateGate(IReadOnlyDictionary<string, object?> features)
    {
        var allowedByDefault = new Dictionary<string, object?>(features);
        allowedByDefault.TryAdd("workspace_access", true);
        return new(new FixedBillingGateway(new BillingEntitlements(
            "kanban_tasker",
            "account-1",
            "free",
            "none",
            allowedByDefault)));
    }

    private sealed class FixedBillingGateway(BillingEntitlements entitlements, Exception? failure = null) : IBillingGateway
    {
        public bool IsEnabled => true;
        public bool UsesManagedCatalog { get; init; } = true;

        public Task<BillingEntitlements> GetEntitlementsAsync(
            string accountId,
            CancellationToken cancellationToken = default) =>
            failure is null ? Task.FromResult(entitlements) : Task.FromException<BillingEntitlements>(failure);

        public Task<BillingEntitlements> GetEntitlementsAsync(
            string accountId,
            bool forceRefresh,
            CancellationToken cancellationToken = default) =>
            failure is null ? Task.FromResult(entitlements) : Task.FromException<BillingEntitlements>(failure);

        public Task<IReadOnlyList<BillingPlan>> GetPlansAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<BillingStatus> GetStatusAsync(string accountId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<BillingStatus> GetStatusAsync(string accountId, bool forceRefresh, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<BillingCheckoutResponse> CreateCheckoutSessionAsync(
            string accountId,
            string email,
            string displayName,
            BillingCheckoutRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<BillingCheckoutFinalizeResponse> FinalizeCheckoutSessionAsync(
            string accountId,
            BillingCheckoutFinalizeRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<BillingPortalResponse> CreatePortalSessionAsync(
            string accountId,
            BillingPortalRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task UpdateAccountContactAsync(
            string accountId,
            string email,
            string displayName,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<BillingUsageQuoteResponse> QuoteUsageAsync(
            string accountId,
            BillingUsageQuoteRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<BillingUsageReserveResponse> ReserveUsageAsync(
            string accountId,
            BillingUsageReserveRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<BillingUsageCommitResponse> CommitUsageAsync(
            BillingUsageCommitRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task ReleaseUsageAsync(
            BillingUsageReleaseRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<BillingUsageSummary> GetUsageSummaryAsync(
            string accountId,
            string? meterCode = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<AppleTransactionVerifyResponse> VerifyAppleTransactionAsync(
            string accountId,
            string email,
            string displayName,
            AppleTransactionVerifyRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<BillingAccountDeletionResultDto> DeleteAccountAsync(
            string accountId,
            BillingAccountDeletionRequestDto request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
