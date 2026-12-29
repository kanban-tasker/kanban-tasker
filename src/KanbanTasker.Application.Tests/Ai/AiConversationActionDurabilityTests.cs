using System.Text.Json;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Api.Ai;
using KanbanTasker.Application.Ai;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Ef;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace KanbanTasker.Application.Tests.Ai;

public sealed class AiConversationActionDurabilityTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"ai-actions-{Guid.NewGuid():N}.db");

    [Fact]
    public async Task Foreign_stale_action_cannot_be_changed_by_an_owned_conversation_route()
    {
        var factory = new TestDbContextFactory(new DbContextOptionsBuilder<KanbanDbContext>()
            .UseSqlite($"Data Source={_databasePath}").Options);
        long ownedId;
        long actionId;
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
            db.UserProfiles.AddRange(new UserProfileEntity { Id = 7, SubjectId = "owner" },
                new UserProfileEntity { Id = 8, SubjectId = "other" });
            db.Workspaces.Add(new WorkspaceEntity { Id = 42, Name = "Shared", Slug = "shared" });
            var owned = new AiConversationEntity { WorkspaceId = 42, UserProfileId = 7, Title = "Owned" };
            var foreign = new AiConversationEntity { WorkspaceId = 42, UserProfileId = 8, Title = "Private" };
            var message = new AiConversationMessageEntity { Role = "assistant", Content = "Private action" };
            var action = new AiConversationActionEntity
            {
                Name = "create_task", ArgumentsJson = "{}", Status = "executing",
                ExecutionToken = "other-owner", ExecutionStartedAt = DateTimeOffset.UtcNow.AddMinutes(-10)
            };
            message.Actions.Add(action);
            foreign.Messages.Add(message);
            db.AiConversations.AddRange(owned, foreign);
            await db.SaveChangesAsync();
            ownedId = owned.Id;
            actionId = action.Id;
        }
        var executor = new ReadToolExecutor("Must not execute");
        var service = new AiConversationService(
            factory,
            new AiAccountingPersistence(new EfAiAccountingRepository(factory)),
            new UnusedAssistantService(),
            executor,
            new AllowAllFeatureGate(),
            new UnusedUsageGate(),
            new KanbanTasker.Application.Ai.Region.AiRegionalPolicy(new SupportedAiRegion()));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.ExecuteActionAsync(
            new WorkspaceSession(7, 42, "Shared"), ownedId, actionId));
        Assert.Equal(0, executor.CallCount);
        await using var verify = factory.CreateDbContext();
        var unchanged = await verify.AiConversationActions.SingleAsync();
        Assert.Equal("executing", unchanged.Status);
        Assert.Equal("other-owner", unchanged.ExecutionToken);
        Assert.Empty(unchanged.ResultContent);
    }

    [Fact]
    public async Task ExecuteAsync_claims_once_and_uses_conversation_workspace()
    {
        var options = new DbContextOptionsBuilder<KanbanDbContext>()
            .UseSqlite($"Data Source={_databasePath}")
            .Options;
        var factory = new TestDbContextFactory(options);
        long conversationId;
        long actionId;
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
            db.UserProfiles.Add(new UserProfileEntity { Id = 7, SubjectId = "user-7", DisplayName = "User" });
            db.Workspaces.Add(new WorkspaceEntity { Id = 42, Name = "Scoped", Slug = "scoped" });
            var conversation = new AiConversationEntity
            {
                WorkspaceId = 42,
                UserProfileId = 7,
                Title = "Conversation"
            };
            var message = new AiConversationMessageEntity { Role = "assistant", Content = "Action" };
            var action = new AiConversationActionEntity
            {
                Name = "create_task",
                ArgumentsJson = JsonSerializer.Serialize(new { workspaceId = 999, title = "Safe" }),
                Status = "pending"
            };
            message.Actions.Add(action);
            conversation.Messages.Add(message);
            db.AiConversations.Add(conversation);
            await db.SaveChangesAsync();
            conversationId = conversation.Id;
            actionId = action.Id;
        }

        var executor = new BlockingToolExecutor();
        var service = new AiConversationService(
            factory,
            new AiAccountingPersistence(new EfAiAccountingRepository(factory)),
            new UnusedAssistantService(),
            executor,
            new AllowAllFeatureGate(),
            new UnusedUsageGate(),
            new KanbanTasker.Application.Ai.Region.AiRegionalPolicy(new SupportedAiRegion()));
        var session = new WorkspaceSession(7, 42, "Scoped");

        var first = service.ExecuteActionAsync(session, conversationId, actionId);
        var startedOrCompleted = await Task.WhenAny(executor.Started.Task, first).WaitAsync(TimeSpan.FromSeconds(5));
        if (startedOrCompleted == first)
        {
            await first;
        }
        var conflict = await Assert.ThrowsAsync<AiConversationConflictException>(
            () => service.ExecuteActionAsync(session, conversationId, actionId));
        executor.Continue.TrySetResult();
        var result = await first;

        Assert.Equal("ai_action_in_progress", conflict.Code);
        Assert.True(result.Result.Success);
        Assert.Equal(1, executor.CallCount);
        Assert.Equal(42, executor.LastCall!.Arguments.GetProperty("workspaceId").GetInt32());

        long staleActionId;
        await using (var db = factory.CreateDbContext())
        {
            var messageId = await db.AiConversationMessages
                .Where(message => message.ConversationId == conversationId)
                .Select(message => message.Id)
                .SingleAsync();
            var staleAction = new AiConversationActionEntity
            {
                ConversationMessageId = messageId,
                Name = "create_task",
                ArgumentsJson = "{}",
                Status = "executing",
                ExecutionToken = "abandoned",
                ExecutionStartedAt = DateTimeOffset.UtcNow.AddMinutes(-6)
            };
            db.AiConversationActions.Add(staleAction);
            await db.SaveChangesAsync();
            staleActionId = staleAction.Id;
        }

        var staleResult = await service.ExecuteActionAsync(session, conversationId, staleActionId);
        Assert.Equal("execution_unknown", staleResult.Action.Status);
        Assert.False(staleResult.Result.Success);
        Assert.Equal(1, executor.CallCount);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (File.Exists(_databasePath))
        {
            File.Delete(_databasePath);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Read_result_is_identical_after_retry_and_reopen_without_executing_or_charging_again(bool oversized)
    {
        var factory = new TestDbContextFactory(new DbContextOptionsBuilder<KanbanDbContext>().UseSqlite($"Data Source={_databasePath}").Options);
        long conversationId;
        long actionId;
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
            db.UserProfiles.Add(new UserProfileEntity { Id = 7, SubjectId = "user-7", DisplayName = "User" });
            db.Workspaces.Add(new WorkspaceEntity { Id = 42, Name = "Scoped", Slug = "scoped" });
            var conversation = new AiConversationEntity { WorkspaceId = 42, UserProfileId = 7, Title = "Read result" };
            var message = new AiConversationMessageEntity { Role = "assistant", Content = "I will look.", ChargedCredits = 9 };
            var action = new AiConversationActionEntity { Name = "search_tasks", ArgumentsJson = "{}", Status = "pending", IsAutoApplied = true };
            message.Actions.Add(action);
            conversation.Messages.Add(message);
            db.AiConversations.Add(conversation);
            await db.SaveChangesAsync();
            conversationId = conversation.Id;
            actionId = action.Id;
        }
        var content = oversized ? new string('x', 5000) : "Found 1 task.\n\n- [Check results](/boards?workspaceId=42&taskId=61&boardId=7) — Release · Open";
        var executor = new ReadToolExecutor(content);
        var service = new AiConversationService(
            factory,
            new AiAccountingPersistence(new EfAiAccountingRepository(factory)),
            new UnusedAssistantService(),
            executor,
            new AllowAllFeatureGate(),
            new UnusedUsageGate(),
            new KanbanTasker.Application.Ai.Region.AiRegionalPolicy(new SupportedAiRegion()));
        var session = new WorkspaceSession(7, 42, "Scoped");
        var initial = await service.ExecuteActionAsync(session, conversationId, actionId);
        var retry = await service.ExecuteActionAsync(session, conversationId, actionId);
        var reopened = await service.GetAsync(session, conversationId);
        Assert.Equal(1, executor.CallCount);
        Assert.Equal(initial.Result.Content, initial.Action.ResultContent);
        Assert.Equal(initial.Result.Content, retry.Result.Content);
        Assert.Equal(initial.Result.Content, reopened.Messages.Single().Actions.Single().ResultContent);
        Assert.Equal(9, reopened.Messages.Single().ChargedCredits);
        Assert.True(initial.Result.Content.Length <= 4000);
        if (!oversized) Assert.Equal(content, initial.Result.Content);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.GetAsync(new WorkspaceSession(8, 42, "Other account"), conversationId));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.GetAsync(new WorkspaceSession(7, 43, "Other workspace"), conversationId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Executor_failure_or_lost_finalization_never_replays_after_reopen(bool loseFinalization)
    {
        var factory = new TestDbContextFactory(new DbContextOptionsBuilder<KanbanDbContext>()
            .UseSqlite($"Data Source={_databasePath}").Options);
        long conversationId;
        long actionId;
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
            db.UserProfiles.Add(new UserProfileEntity { Id = 7, SubjectId = "owner" });
            db.Workspaces.Add(new WorkspaceEntity { Id = 42, Name = "Scoped", Slug = "scoped" });
            var conversation = new AiConversationEntity { WorkspaceId = 42, UserProfileId = 7, Title = "Uncertain" };
            var message = new AiConversationMessageEntity { Role = "assistant", Content = "Saved" };
            message.Actions.Add(new AiConversationActionEntity { Name = "update_task", Status = "pending", IsAutoApplied = true });
            conversation.Messages.Add(message);
            db.AiConversations.Add(conversation);
            await db.SaveChangesAsync();
            conversationId = conversation.Id;
            actionId = message.Actions.Single().Id;
        }
        var executor = new InterruptedExecutor(factory, actionId, loseFinalization);
        var service = new AiConversationService(
            factory,
            new AiAccountingPersistence(new EfAiAccountingRepository(factory)),
            new UnusedAssistantService(),
            executor,
            new AllowAllFeatureGate(),
            new UnusedUsageGate(),
            new KanbanTasker.Application.Ai.Region.AiRegionalPolicy(new SupportedAiRegion()));
        var session = new WorkspaceSession(7, 42, "Scoped");
        await Assert.ThrowsAnyAsync<Exception>(() => service.ExecuteActionAsync(session, conversationId, actionId));
        var reopened = await service.GetAsync(session, conversationId);
        Assert.Equal(loseFinalization ? "executing" : "failed", reopened.Messages.Single().Actions.Single().Status);
        if (loseFinalization)
        {
            await Assert.ThrowsAsync<AiConversationConflictException>(() => service.ExecuteActionAsync(session, conversationId, actionId));
            await using var db = factory.CreateDbContext();
            await db.AiConversationActions.Where(action => action.Id == actionId).ExecuteUpdateAsync(setters =>
                setters.SetProperty(action => action.ExecutionStartedAt, DateTimeOffset.UtcNow.AddMinutes(-6)));
        }
        var retry = await service.ExecuteActionAsync(session, conversationId, actionId);
        Assert.Equal(loseFinalization ? "execution_unknown" : "failed", retry.Action.Status);
        Assert.False(retry.Result.Success);
        await service.ExecuteActionAsync(session, conversationId, actionId);
        Assert.Equal(1, executor.CallCount);
    }

    private sealed class InterruptedExecutor(TestDbContextFactory factory, long actionId, bool loseFinalization) : IAiToolExecutor
    {
        public int CallCount { get; private set; }
        public async Task<AiToolResult> ExecuteAsync(AiToolCall call, CancellationToken cancellationToken = default)
        {
            CallCount++;
            await using var db = factory.CreateDbContext();
            Assert.Equal("executing", (await db.AiConversationActions.SingleAsync(action => action.Id == actionId)).Status);
            if (!loseFinalization) throw new InvalidOperationException("Isolated executor failure");
            await db.AiConversationActions.Where(action => action.Id == actionId).ExecuteUpdateAsync(setters =>
                setters.SetProperty(action => action.ExecutionToken, "retired-finalization-token"));
            return new AiToolResult(call.Name, true, "Tool completed but receipt finalization was lost");
        }
    }

    private sealed class ReadToolExecutor(string content) : IAiToolExecutor
    {
        public int CallCount { get; private set; }
        public Task<AiToolResult> ExecuteAsync(AiToolCall call, CancellationToken cancellationToken = default)
        {
            CallCount++;
            Assert.Equal(42, call.Arguments.GetProperty("workspaceId").GetInt32());
            return Task.FromResult(new AiToolResult(call.Name, true, content));
        }
    }

    private sealed class TestDbContextFactory(DbContextOptions<KanbanDbContext> options) : IDbContextFactory<KanbanDbContext>
    {
        public KanbanDbContext CreateDbContext() => new(options);
    }

    private sealed class BlockingToolExecutor : IAiToolExecutor
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int CallCount { get; private set; }
        public AiToolCall? LastCall { get; private set; }

        public async Task<AiToolResult> ExecuteAsync(AiToolCall call, CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastCall = call;
            Started.TrySetResult();
            await Continue.Task.WaitAsync(cancellationToken);
            return new AiToolResult(call.Name, true, "Applied");
        }
    }

    private sealed class UnusedAssistantService : IAiAssistantService
    {
        public Task<AiChatResponse> ChatAsync(AiChatRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class UnusedUsageGate : IDurableBillingUsageGate
    {
        public PreparedAiUsageReservation PrepareReservation(string accountId, AiChatRequest request, string idempotencyKey) => throw new NotSupportedException();
        public Task<BillingUsageReservation> ReservePreparedAsync(PreparedAiUsageReservation prepared, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public PreparedAiUsageCommit PrepareCommit(BillingUsageReservation reservation, AiChatResponse response, AiUsageCharge charge) => throw new NotSupportedException();
        public Task<BillingUsageCommitResponse?> CommitPreparedAsync(PreparedAiUsageCommit prepared, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BillingUsageReservation> ReserveAiChatAsync(string accountId, AiChatRequest request, string idempotencyKey, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public AiUsageCharge CalculateCharge(BillingUsageReservation reservation, AiUsageMetadata? usage) =>
            throw new NotSupportedException();
        public Task<BillingUsageCommitResponse?> CommitAsync(BillingUsageReservation reservation, AiChatResponse response, AiUsageCharge charge, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task ReleaseAsync(BillingUsageReservation reservation, string reason, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class AllowAllFeatureGate : IBillingFeatureGate
    {
        public Task EnsureWorkspaceAccessAllowedAsync(string accountId, CancellationToken cancellationToken = default, bool forceRefresh = false) => Task.CompletedTask;
        public Task EnsureAiAssistantAllowedAsync(string accountId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureWorkspaceCreationAllowedAsync(string accountId, int currentWorkspaceCount, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<WorkspaceCreationPolicy> GetWorkspaceCreationPolicyAsync(string accountId, CancellationToken cancellationToken = default) =>
            Task.FromResult(WorkspaceCreationPolicy.Unlimited);
        public Task EnsureBoardCreationAllowedAsync(string accountId, int currentBoardCount, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureTaskCreationAllowedAsync(string accountId, int currentTaskCount, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureListCreationAllowedAsync(string accountId, int currentListCount, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureListItemCreationAllowedAsync(string accountId, int currentListItemCount, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureMicrosoftTodoAllowedAsync(string accountId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureWorkspaceImportAllowedAsync(string accountId, int currentWorkspaceCount, int currentBoardCount, int currentTaskCount, int currentListCount, int currentListItemCount, int incomingWorkspaceCount, int incomingBoardCount, int incomingTaskCount, int incomingListCount, int incomingListItemCount, int incomingAttachmentCount, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<AttachmentStoragePolicy> GetAttachmentStoragePolicyAsync(string accountId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AttachmentStoragePolicy(true, null, false));
    }
}
