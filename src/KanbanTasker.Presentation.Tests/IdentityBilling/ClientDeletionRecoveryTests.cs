using System.Net;
using System.Net.Http.Json;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Fact]
    public async Task LostAdmissionResponseCannotStartAnotherDeletionAfterRestartOrCurrentNotFound()
    {
        var store = new DeletionReceiptStore { Value = null };
        var admissions = 0;
        using var http = new HttpClient(new DeletionHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/current", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
                { Content = JsonContent.Create(new { code = "account_deletion_operation_not_found" }) });
            admissions++;
            Assert.True(store.Value!.AwaitingAdmission);
            throw new HttpRequestException("Synthetic response loss");
        })) { BaseAddress = new("https://kanban.test/") };
        ClientAccountDeletionService Create() => new(new(http), new DeletionTokens(), DeletionSession(), store, new DeletionSessionControl());
        await Assert.ThrowsAsync<HttpRequestException>(() => Create().BeginAsync(new(7, 1), new("DELETE", null, false), default));
        store.Value = store.Value! with { NextCheckAt = DateTimeOffset.UtcNow.AddSeconds(-1) };
        var recovered = await Create().BeginAsync(new(7, 1), new("DELETE", null, false), default);
        Assert.Equal("account_deletion_admission_uncertain", recovered.FailureCode);
        Assert.Equal(1, admissions);
    }

    [Fact]
    public async Task RestartPreservesPendingCooldownWithoutStatusOrAcknowledgmentRequests()
    {
        var store = new DeletionReceiptStore();
        var requests = 0;
        using var http = new HttpClient(new DeletionHandler(_ =>
        { requests++; return Task.FromResult(DeletionResponse("pending")); })) { BaseAddress = new("https://kanban.test/") };
        ClientAccountDeletionService Create() => new(new(http), new DeletionTokens(), DeletionSession(), store, new DeletionSessionControl());
        await Create().RecoverAsync(new(7, 1), default);
        Assert.Equal(2, requests);
        var recovered = await Create().RecoverAsync(new(7, 1), default);
        Assert.Equal("pending", recovered!.State);
        Assert.InRange(recovered.RetryAfterSeconds, 1, 30);
        Assert.Equal(2, requests);
    }

    [Fact]
    public async Task ExpiredReceiptIsScrubbedButDoesNotPermitAnotherAdmission()
    {
        var store = new DeletionReceiptStore
        { Value = new(7, "operation", "synthetic", DateTimeOffset.UtcNow.AddDays(-8)) };
        using var http = new HttpClient(new DeletionHandler(_ => throw new InvalidOperationException("Expired recovery cannot use the network.")))
            { BaseAddress = new("https://kanban.test/") };
        var service = new ClientAccountDeletionService(new(http), new DeletionTokens(), DeletionSession(), store, new DeletionSessionControl());
        Assert.Equal("reconciliation_required", (await service.BeginAsync(new(7, 1), new("DELETE", null, false), default)).State);
        Assert.Equal(string.Empty, store.Value!.StatusReceipt);
        Assert.Equal("operation", store.Value.OperationId);
    }

    [Fact]
    public async Task CompletedMarkerErasesReceiptBeforeUiCleanupAndRecoversAcrossRestart()
    {
        var store = new DeletionReceiptStore();
        var requests = 0;
        using var http = new HttpClient(new DeletionHandler(_ =>
        {
            requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = JsonContent.Create(new AccountDeletionOperationDto("completed", true, null, 0, "synthetic", "operation",
                ["Cancel your store subscription separately."], ["store_subscription"] )) });
        })) { BaseAddress = new("https://kanban.test/") };
        ClientAccountDeletionService Create() => new(new(http), new DeletionTokens(), DeletionSession(), store, new DeletionSessionControl());
        await Create().RecoverAsync(new(7, 1), default);
        Assert.Equal(string.Empty, store.Value!.StatusReceipt);
        Assert.True(store.Value.ConfirmedCompletion);
        store.Value = store.Value with { FirstSavedAt = DateTimeOffset.UtcNow.AddDays(-8) };
        var restarted = Create();
        var completed = await restarted.RecoverAsync(new(7, 1), default);
        Assert.True(completed!.Deleted);
        Assert.Equal("store_subscription", Assert.Single(completed.WarningCodes!));
        Assert.Equal(1, requests);
        restarted.CompleteLocalRecovery(new(7, 1), "operation");
        restarted.AcknowledgeLocalCleanup(new(7, 1), "operation");
        Assert.Null(store.Value);
    }

    [Fact]
    public async Task PendingDeletionRecoveryNeverRepeatsAdmissionOrClearsTheSession()
    {
        var store = new DeletionReceiptStore();
        var control = new DeletionSessionControl();
        using var http = new HttpClient(new DeletionHandler(request =>
        {
            Assert.True(request.RequestUri!.AbsolutePath.EndsWith("/operations/status", StringComparison.Ordinal)
                || request.RequestUri.AbsolutePath.EndsWith("/operations/acknowledge", StringComparison.Ordinal));
            return Task.FromResult(DeletionResponse("pending"));
        })) { BaseAddress = new("https://kanban.test/") };
        var service = new ClientAccountDeletionService(new(http), new DeletionTokens(), DeletionSession(), store, control);
        var result = await service.BeginAsync(new(7, 1), new("DELETE", null, false), default);
        Assert.Equal("pending", result.State);
        Assert.Throws<InvalidOperationException>(() => service.CompleteLocalRecovery(new(7, 1), "operation"));
        Assert.Equal(0, control.Completions);
        Assert.NotNull(store.Value);
    }

    [Fact]
    public async Task FailedProtectedSaveCannotAcknowledgeDestructiveWork()
    {
        var store = new DeletionReceiptStore { FailSave = true };
        var requests = 0;
        using var http = new HttpClient(new DeletionHandler(request =>
        {
            requests++;
            Assert.EndsWith("/operations/status", request.RequestUri!.AbsolutePath);
            return Task.FromResult(DeletionResponse("pending"));
        })) { BaseAddress = new("https://kanban.test/") };
        var service = new ClientAccountDeletionService(new(http), new DeletionTokens(), DeletionSession(), store, new DeletionSessionControl());
        await Assert.ThrowsAsync<IOException>(() => service.RecoverAsync(new(7, 1), default));
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task UnauthorizedAcknowledgmentUsesSavedReceiptInsteadOfAssumingCompletion()
    {
        var requests = 0;
        using var http = new HttpClient(new DeletionHandler(request =>
        {
            requests++;
            if (request.RequestUri!.AbsolutePath.EndsWith("/acknowledge", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            return Task.FromResult(DeletionResponse(requests > 1 ? "completed" : "pending"));
        })) { BaseAddress = new("https://kanban.test/") };
        var service = new ClientAccountDeletionService(new(http), new DeletionTokens(), DeletionSession(), new DeletionReceiptStore(), new DeletionSessionControl());
        Assert.True((await service.RecoverAsync(new(7, 1), default))!.Deleted);
        Assert.Equal(3, requests);
    }

    [Fact]
    public async Task OnlyVerifiedMatchingCompletionCanClearTheOriginalSessionAndReceipt()
    {
        var store = new DeletionReceiptStore();
        var control = new DeletionSessionControl();
        using var http = new HttpClient(new DeletionHandler(_ => Task.FromResult(DeletionResponse("completed"))))
            { BaseAddress = new("https://kanban.test/") };
        var service = new ClientAccountDeletionService(new(http), new DeletionTokens(), DeletionSession(), store, control);
        Assert.True((await service.RecoverAsync(new(7, 1), default))!.Deleted);
        service.CompleteLocalRecovery(new(7, 1), "operation");
        Assert.Equal(1, control.Completions);
        Assert.True(store.Value!.ConfirmedCompletion);
        Assert.Equal(string.Empty, store.Value.StatusReceipt);
    }

    [Fact]
    public async Task DelayedDeletionStatusCannotWriteOrClearAReplacementAccount()
    {
        var store = new DeletionReceiptStore();
        var control = new DeletionSessionControl();
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var current = true;
        using var http = new HttpClient(new DeletionHandler(_ => pending.Task)) { BaseAddress = new("https://kanban.test/") };
        var service = new ClientAccountDeletionService(new(http), new DeletionTokens(), DeletionSession(() => current), store, control);
        var recovery = service.RecoverAsync(new(7, 1), default);
        current = false;
        pending.SetResult(DeletionResponse("completed"));
        await Assert.ThrowsAsync<OperationCanceledException>(() => recovery);
        Assert.Equal(0, control.Completions);
        Assert.Equal(0, store.Saves);
        Assert.NotNull(store.Value);
    }

    [Fact]
    public async Task AnotherOperationStatusCannotBeAppliedToSavedReceipt()
    {
        var store = new DeletionReceiptStore();
        using var http = new HttpClient(new DeletionHandler(_ => Task.FromResult(DeletionResponse("completed", "other"))))
            { BaseAddress = new("https://kanban.test/") };
        var service = new ClientAccountDeletionService(new(http), new DeletionTokens(), DeletionSession(), store, new DeletionSessionControl());
        await Assert.ThrowsAsync<InvalidDataException>(() => service.RecoverAsync(new(7, 1), default));
        Assert.Equal(0, store.Saves);
    }

    private static IBackendSessionService DeletionSession(Func<bool>? current = null) => CreateProxy<IBackendSessionService>(method => method.Name switch
    {
        "GetRememberedUser" => new AuthUserDto { Id = current?.Invoke() == false ? 8 : 7 },
        "get_AuthenticationGeneration" => current?.Invoke() == false ? 2L : 1L,
        _ => throw new InvalidOperationException(method.Name)
    });

    private static HttpResponseMessage DeletionResponse(string state, string operationId = "operation") => new(HttpStatusCode.OK)
    { Content = JsonContent.Create(new AccountDeletionOperationDto(state, state == "completed", null, 30, "synthetic", operationId)) };

    private sealed class DeletionReceiptStore : IClientAccountDeletionReceiptStore
    {
        public AccountDeletionRecoveryReceipt? Value = new(7, "operation", "synthetic", DateTimeOffset.UtcNow);
        public int Saves;
        public bool FailSave;
        public int? LastAccountId => Value?.AccountId;
        public AccountDeletionRecoveryReceipt? Read(int accountId) => Value?.AccountId == accountId ? Value : null;
        public void Save(AccountDeletionRecoveryReceipt receipt)
        {
            if (FailSave) throw new IOException("Synthetic protected-store failure");
            Saves++;
            Value = receipt;
        }
        public void Remove(int accountId, string operationId) { if (Value?.AccountId == accountId && Value.OperationId == operationId) Value = null; }
    }

    private sealed class DeletionSessionControl : IClientAccountDeletionSessionControl
    {
        public int Completions;
        public Task<string> ReauthorizeDeletionAsync(ClientAccountDeletionOwner owner, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public void CommitRecoveryState(ClientAccountDeletionOwner owner, Action commit) => commit();
        public void CompleteDeletedAccount(ClientAccountDeletionOwner owner) => Completions++;
    }

    private sealed class DeletionTokens : IApiAccessTokenProvider
    {
        public Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>("synthetic-token");
    }

    private sealed class DeletionHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }
}
