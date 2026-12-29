using System.Reflection;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Fact]
    public async Task LocalBoardTagsCaptureWorkspaceAndRejectLateModeChange()
    {
        var cloud = false;
        var captures = 0;
        var local = CreateProxy<ITagServices>(_ =>
        {
            cloud = true;
            return new List<TaskTagDto> { new() { Name = "Old owner", WorkspaceId = 11 } };
        });
        var tags = CreateProxy<ILocalTagServices>(method =>
        {
            Assert.Equal(nameof(IClientLocalTagScopeFactory.CaptureLocalWorkspace), method.Name);
            Assert.Equal(11, TestProxy.CurrentArguments![0]);
            captures++;
            return local;
        });
        var mode = CreateProxy<IWorkspaceDataModeService>(method => method.Name == "get_IsCloudMode" ? cloud : DefaultValue(method.ReturnType));
        var model = new BoardViewModel(SummaryBoard(), CreateProxy<IBoardServices>(), CreateProxy<IBoardReadService>(),
            CreateProxy<ITaskServices>(), tags, dataModeService: mode);
        var read = typeof(BoardViewModel).GetMethod("RefreshTagCatalogAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => (Task)read.Invoke(model, null)!);
        Assert.Equal(1, captures);
        Assert.Empty(model.TagCatalog);
    }

    [Fact]
    public async Task LegacyCloudTagRefreshUsesOwnedReaderWithoutLocalFallback()
    {
        var account = new ClientBillingAccountContext(7, 1);
        var reader = CreateProxy<ILegacyTagReader>(method =>
        {
            Assert.Equal(nameof(IClientTaskTagSelectionReader.ReadLegacyTagsAsync), method.Name);
            Assert.Equal(account, TestProxy.CurrentArguments![2]);
            return Task.FromResult<IReadOnlyList<TaskTagDto>>([new() { Name = "Owned", WorkspaceId = 11 }]);
        });
        var model = SummaryModel();
        model.ConfigureCloudPaging(reader, 11, account, () => true, action => action());
        var read = typeof(BoardViewModel).GetMethod("RefreshTagCatalogAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await (Task)read.Invoke(model, null)!;
        Assert.Equal("Owned", Assert.Single(model.TagCatalog).Name);
    }

    public interface ILocalTagServices : ITagServices, IClientLocalTagScopeFactory { }
    public interface ILegacyTagReader : IClientBoardPageReader, IClientTaskTagSelectionReader { }
}
