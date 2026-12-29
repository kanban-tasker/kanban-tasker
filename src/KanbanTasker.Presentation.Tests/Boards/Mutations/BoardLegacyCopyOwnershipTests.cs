using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    public interface ILocalCopyLists : IListServices, IClientLocalListScopeFactory { }
    public interface ILegacyCopyReader : IClientBoardPageReader, IClientBoardDestinationSession { }

    [Fact]
    public async Task LegacyLocalCopyReadsAndWritesOnlyCapturedLocalListService()
    {
        var calls = new List<string>();
        var local = CreateProxy<IListServices>(method =>
        {
            calls.Add(method.Name);
            return method.Name == nameof(IListServices.GetLists)
                ? new List<TaskListDto> { new() { Id = 5, WorkspaceId = 11 } }
                : new RowOpResult<TaskListItemDto>(new() { Id = 8, ListId = 5 }) { Success = true };
        });
        var ambient = CreateProxy<ILocalCopyLists>(method =>
        {
            Assert.Equal(nameof(IClientLocalListScopeFactory.CaptureLocalWorkspace), method.Name);
            Assert.Equal(11, TestProxy.CurrentArguments![0]);
            return local;
        });
        var model = new BoardViewModel(SummaryBoard(), CreateProxy<IBoardServices>(), CreateProxy<IBoardReadService>(),
            CreateProxy<ITaskServices>(), CreateProxy<ITagServices>(), ambient);
        Assert.Single(await model.GetTaskCopyTargetListsAsync());
        await model.CopyTaskToListAsync(77, 5);
        Assert.Equal([nameof(IListServices.GetLists), nameof(IListServices.ConvertTaskToItem)], calls);
        Assert.Equal("Task copied to list.", model.TaskNavigationStatusMessage);
    }

    [Fact]
    public async Task LegacyCloudCopyLateResultCannotPublishToReplacementOwner()
    {
        var current = true;
        var reply = new TaskCompletionSource<TaskListItemDto>();
        var reader = CreateProxy<ILegacyCopyReader>(method =>
        {
            Assert.Equal(nameof(IClientBoardDestinationSession.CopyTaskToListAsync), method.Name);
            Assert.Equal(new ClientBillingAccountContext(7, 1), TestProxy.CurrentArguments![3]);
            return reply.Task;
        });
        var model = SummaryModel();
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => current, action => action());
        var copy = model.CopyTaskToListAsync(77, 5);
        current = false;
        reply.SetResult(new() { Id = 8, ListId = 5 });
        await copy;
        Assert.NotEqual("Task copied to list.", model.TaskNavigationStatusMessage);
    }

    [Fact]
    public async Task LegacyLocalCopyLostAcknowledgmentCannotBlindlyResubmit()
    {
        var calls = 0;
        var lists = CreateProxy<IListServices>(_ => { calls++; throw new IOException("Unknown acknowledgment"); });
        var model = new BoardViewModel(SummaryBoard(), CreateProxy<IBoardServices>(), CreateProxy<IBoardReadService>(),
            CreateProxy<ITaskServices>(), CreateProxy<ITagServices>(), lists);
        await model.CopyTaskToListAsync(77, 5);
        await model.CopyTaskToListAsync(77, 5);
        Assert.Equal(1, calls);
        Assert.True(model.CopyResultUnknown);
    }
}

public sealed partial class RemoteBoardPagingTests
{
    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task LegacyCopyCatalogOnlyFallsBackForCapabilityAbsence(HttpStatusCode capabilityStatus)
    {
        var catalogCalls = 0;
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("/paging/capabilities")) return new(capabilityStatus);
            catalogCalls++;
            Assert.EndsWith("/workspaces/11/lists", request.RequestUri.AbsolutePath);
            return Json(CanonicalCollectionFixtures.Lists([new() { Id = 5, WorkspaceId = 11 }]));
        });
        var operation = Create(transport).ReadLegacyCopyListsAsync(11, new(7, 1), default);
        if (capabilityStatus == HttpStatusCode.NotFound) Assert.Single(await operation);
        else await Assert.ThrowsAsync<KanbanApiException>(() => operation);
        Assert.Equal(capabilityStatus == HttpStatusCode.NotFound ? 1 : 0, catalogCalls);
    }
}
