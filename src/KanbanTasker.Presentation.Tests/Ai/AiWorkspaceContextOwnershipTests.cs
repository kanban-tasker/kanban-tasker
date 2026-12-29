using System.Net;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.Ai;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class AiWorkspaceContextPagingTests
{
    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    public async Task MissingContextContractNeverEnumeratesBoardsTasksColumnsOrCachedActivity(HttpStatusCode status)
    {
        var requests = new List<string>();
        using var handler = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            var path = request.RequestUri!.AbsolutePath;
            requests.Add(path);
            Assert.EndsWith("capabilities", path);
            return new(status);
        });
        var activity = Proxy<IRecentTaskActivityContextStore>(_ => throw new InvalidOperationException("No cached activity read is authorized."));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(handler, out _, activity).BuildContextMessageAsync());
        Assert.Single(requests);
    }

    [Fact]
    public async Task ContextStopsAfterAccountChangeDuringCapabilityReadBeforeAnySnapshotRead()
    {
        WorkspacesViewModelTests.SessionProxy? owner = null;
        var calls = 0;
        using var handler = new Handler(request =>
        {
            calls++;
            Assert.EndsWith("capabilities", request.RequestUri!.AbsolutePath);
            owner!.Generation++;
            return Json(new PagingCapabilitiesDto(1, 50, 100, ["ai-workspace-context"]));
        });
        var provider = Create(handler, out owner);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.BuildContextMessageAsync());
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalContextCapturesAdaptersAndRejectsModeChangeDuringQueuedRead(bool optionsOnly)
    {
        var cloud = false;
        var localBoards = Proxy<IBoardServices>(method =>
        {
            if (method.Name == nameof(IBoardServices.GetBoards))
            {
                cloud = true;
                return new List<BoardDto> { new() { Id = 7, WorkspaceId = 11, Name = "Original local" } };
            }
            return new List<ColumnDto>();
        });
        var localTasks = Proxy<ITaskServices>(_ => new List<TaskDto>());
        var boards = Proxy<ILocalContextBoards>(method => method.Name == nameof(IClientLocalBoardScopeFactory.CaptureLocalWorkspace)
            ? localBoards : throw new InvalidOperationException("Do not use ambient board mode."));
        var tasks = Proxy<ILocalContextTasks>(method => method.Name == nameof(IClientLocalTaskScopeFactory.CaptureLocalWorkspace)
            ? localTasks : throw new InvalidOperationException("Do not use ambient task mode."));
        var mode = Proxy<IWorkspaceDataModeService>(method => method.Name == "get_IsCloudMode" ? cloud : throw new NotSupportedException());
        var provider = new AiWorkspaceContextProvider(boards, tasks,
            Proxy<IRecentTaskActivityContextStore>(_ => new List<TaskActivityEntryDto>()),
            workspace: DispatchProxy.Create<IWorkspaceContext, BoardsDiscoveryPagingTests.Source>(), dataMode: mode);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            if (optionsOnly) await provider.GetAvailableContextsAsync();
            else await provider.BuildContextMessageAsync();
        });
    }

    [Fact]
    public async Task LocalContextReadFailureIsNotReportedAsAnEmptyWorkspace()
    {
        var provider = new AiWorkspaceContextProvider(Proxy<IBoardServices>(_ => throw new IOException("Local read failed")),
            Proxy<ITaskServices>(_ => new List<TaskDto>()), Proxy<IRecentTaskActivityContextStore>(_ => new List<TaskActivityEntryDto>()));
        await Assert.ThrowsAsync<IOException>(() => provider.BuildContextMessageAsync());
    }

    public interface ILocalContextBoards : IBoardServices, IClientLocalBoardScopeFactory { }
    public interface ILocalContextTasks : ITaskServices, IClientLocalTaskScopeFactory { }
    private static T Proxy<T>(Func<MethodInfo, object?> respond) where T : class
    {
        var value = DispatchProxy.Create<T, ContextProxy>();
        ((ContextProxy)(object)value).Respond = respond;
        return value;
    }
    public class ContextProxy : DispatchProxy
    {
        public Func<MethodInfo, object?> Respond { get; set; } = null!;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Respond(targetMethod!);
    }
}
