using System.Net;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.DataMode;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteBoardPagingTests
{
    [Theory]
    [InlineData("add")]
    [InlineData("update")]
    [InlineData("delete")]
    public async Task ActivityMutationsUseCapturedTokenAndRejectLateOwner(string operation)
    {
        var session = DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>();
        var state = (WorkspacesViewModelTests.SessionProxy)(object)session;
        var calls = 0;
        using var transport = new Handler(request =>
        {
            calls++;
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            Assert.Contains("/workspaces/11/tasks/77/activity", request.RequestUri!.AbsolutePath);
            state.Id = 8;
            state.Generation = 2;
            return operation == "delete" ? new(HttpStatusCode.NoContent) : Json(new TaskActivityEntryDto { Id = 4, TaskId = 77 });
        });
        var auth = new AuthHeaderHandler(new TokenProvider("replacement-token")) { InnerHandler = transport };
        var reader = new RemoteBoardReadService(new KanbanApiClient(new HttpClient(auth) { BaseAddress = new("https://paging.test/") }),
            DispatchProxy.Create<IWorkspaceContext, BoardsDiscoveryPagingTests.Source>(), session, new TokenProvider("owner-token"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            if (operation == "delete") await reader.DeleteOwnedActivityAsync(11, 77, 4, default, new(7, 1));
            else await reader.SaveOwnedActivityAsync(11, new() { Id = operation == "add" ? 0 : 4, TaskId = 77, Body = "Original" }, default, new(7, 1));
        });
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ActivityMutationCannotStartAfterAccountChangesWhileTokenIsPending()
    {
        var session = DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>();
        var state = (WorkspacesViewModelTests.SessionProxy)(object)session;
        var tokens = new PendingActivityToken();
        using var transport = new Handler(_ => throw new InvalidOperationException("No HTTP mutation expected."));
        var reader = new RemoteBoardReadService(new KanbanApiClient(new HttpClient(transport) { BaseAddress = new("https://paging.test/") }),
            DispatchProxy.Create<IWorkspaceContext, BoardsDiscoveryPagingTests.Source>(), session, tokens);
        var save = reader.SaveOwnedActivityAsync(11, new() { TaskId = 77, Body = "Draft" }, default, new(7, 1));
        state.Id = 8;
        state.Generation = 2;
        tokens.Value.SetResult("replacement-token");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => save);
    }

    private sealed class PendingActivityToken : IApiAccessTokenProvider
    {
        public TaskCompletionSource<string?> Value { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) => Value.Task;
    }
}

public sealed partial class BoardViewModelStepTests
{
    public interface IActivityMutationReader : IClientBoardPageReader, IClientTaskActivityMutationSession { }

    [Fact]
    public async Task ActivityMutationPublicationRechecksInsideAccountCommit()
    {
        var reader = CreateProxy<IActivityMutationReader>(_ => Task.FromResult(new TaskActivityEntryDto { Id = 5, TaskId = 77 }));
        var model = SummaryModel();
        var commits = 0;
        var current = true;
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => current, action =>
        {
            if (++commits > 1)
            {
                current = false;
                throw new OperationCanceledException();
            }
            action();
        });
        model.CurrentTask = new PresentationTask(new TaskDto { Id = 77 });
        model.IsPaneOpen = true;
        model.ActivityDraftText = "Do not erase";
        await model.PostOrUpdateActivityAsync();
        Assert.Equal(2, commits);
        Assert.Empty(model.CurrentTaskActivityEntries);
        Assert.Equal("Do not erase", model.ActivityDraftText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActivityMutationNeverPublishesIntoReplacementAccountWithSameTaskId(bool delete)
    {
        var pendingSave = new TaskCompletionSource<TaskActivityEntryDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingDelete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = CreateProxy<IActivityMutationReader>(method => method.Name switch
        {
            "SaveOwnedActivityAsync" => pendingSave.Task,
            "DeleteOwnedActivityAsync" => pendingDelete.Task,
            _ => throw new InvalidOperationException(method.Name)
        });
        var model = SummaryModel();
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => true, action => action());
        model.CurrentTask = new PresentationTask(new TaskDto { Id = 77 });
        model.IsPaneOpen = true;
        model.ActivityDraftText = "Original draft";
        var entry = new TaskActivityEntryDto { Id = 4, TaskId = 77 };
        model.CurrentTaskActivityEntries.Add(entry);
        var save = delete ? model.DeleteActivityAsync(entry) : model.PostOrUpdateActivityAsync();
        model.ConfigureCloudPaging(reader, 22, new(8, 2), () => true, action => action());
        model.ActivityDraftText = "Replacement draft";
        pendingSave.TrySetResult(new() { Id = 5, TaskId = 77 });
        pendingDelete.TrySetResult();
        await save;
        Assert.Equal("Replacement draft", model.ActivityDraftText);
        Assert.Same(entry, Assert.Single(model.CurrentTaskActivityEntries));
    }
}
