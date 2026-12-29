using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.DataMode;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteBoardPagingTests
{
    [Theory]
    [InlineData(88, null)]
    [InlineData(null, 99)]
    public async Task ModeAwareEffectiveReadPreservesAnchorDirectionAndQuery(int? anchor, int? before)
    {
        using var transport = new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, ["effective-board-columns", "task-effective-columns",
                    "task-effective-column-move", "effective-column-before-anchors", "effective-column-first-id"]));

            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            Assert.Contains("query=far%20match", request.RequestUri.Query);
            Assert.Contains("pageSize=25", request.RequestUri.Query);
            if (anchor is not null)
            {
                Assert.Contains("anchorColumnId=88", request.RequestUri.Query);
                Assert.DoesNotContain("beforeColumnId=", request.RequestUri.Query);
            }
            else
            {
                Assert.Contains("beforeColumnId=99", request.RequestUri.Query);
                Assert.DoesNotContain("anchorColumnId=", request.RequestUri.Query);
            }

            return Json(new PageDto<BoardColumnSummaryDto>([], null, "42", 0, IsAnchoredWindow: true));
        });
        var composed = new ModeAwareBoardReadService(new(), Create(transport), new TestMode());
        var reader = Assert.IsAssignableFrom<IClientEffectiveBoardPageReader>(composed);

        var page = await reader.ReadEffectiveBoardColumnsPageAsync(11, 7, new() { Query = "far match" },
            new() { PageSize = 25 }, anchor, before, default, new(7, 1));

        Assert.True(page.IsAnchoredWindow);
        Assert.Equal("42", page.CollectionVersion);
    }

    [Fact]
    public async Task ModeAwareColumnEditorUsesConfiguredRevisionAndReversibleReads()
    {
        var reads = 0;
        using var transport = new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, ["effective-board-columns", "task-effective-columns",
                    "task-effective-column-move", "effective-column-before-anchors", "effective-column-first-id"]));

            Assert.EndsWith("/effective-columns", request.RequestUri.AbsolutePath);
            Assert.Contains("pageSize=50", request.RequestUri.Query);
            reads++;
            return Json(new PageDto<BoardColumnSummaryDto>(
                [new(1, 7, "Open", "", 0, 0, 300, "", false, false, false, 0)
                    { DefaultCategory = "Open", FirstConfiguredColumnId = 1 }], null, "42", 1));
        });
        IClientBoardTaskPageReader reader = new ModeAwareBoardReadService(new(), Create(transport), new TestMode());
        Assert.IsAssignableFrom<IClientEffectiveBoardPageReader>(reader);

        using var editor = new ColumnOrderEditSession(reader, 11, 7, new(7, 1), () => true);
        await editor.LoadMoreAsync();

        Assert.Equal("42", editor.RequireRevision());
        Assert.Single(editor.Columns);
        Assert.Equal(1, reads);

        using var boardPages = new BoardTaskPageCollection();
        boardPages.Reset(reader, 11, 7, new(), new(7, 1), () => true);
        Assert.True(boardPages.UsesEffectiveColumns);
        await boardPages.Catalog.LoadMoreAsync();

        // CreatePagedColumnAsync submits this exact revision from the configured header catalog.
        Assert.Equal("42", boardPages.Catalog.CollectionVersion);
        Assert.Single(boardPages.Catalog.Items);
        Assert.Equal(2, reads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ModeAwareEffectiveReadRejectsLocalModeBeforeOrAfterAwait(bool changeDuringRead)
    {
        var mode = new TestMode { IsCloudMode = changeDuringRead };
        var requests = 0;
        using var transport = new Handler(request =>
        {
            requests++;
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, ["effective-board-columns", "task-effective-columns",
                    "task-effective-column-move", "effective-column-before-anchors", "effective-column-first-id"]));

            mode.IsCloudMode = false;
            Assert.Contains("beforeColumnId=99", request.RequestUri.Query);
            return Json(new PageDto<BoardColumnSummaryDto>([], null, "configured-v1", 0, IsAnchoredWindow: true));
        });
        var composed = new ModeAwareBoardReadService(new(), Create(transport), mode);
        var reader = Assert.IsAssignableFrom<IClientEffectiveBoardPageReader>(composed);

        await Assert.ThrowsAsync<OperationCanceledException>(() => reader.ReadEffectiveBoardColumnsPageAsync(
            11, 7, new(), new() { PageSize = 50 }, null, 99, default, new(7, 1)));
        Assert.Equal(changeDuringRead ? 2 : 0, requests);
    }

    private sealed class TestMode : IWorkspaceDataModeService
    {
        public event EventHandler? ModeChanged { add { } remove { } }
        public bool IsCloudMode { get; set; } = true;
        public WorkspaceDataMode CurrentMode => IsCloudMode ? WorkspaceDataMode.Cloud : WorkspaceDataMode.Local;

        public Task SetModeAsync(WorkspaceDataMode mode)
        {
            IsCloudMode = mode == WorkspaceDataMode.Cloud;
            return Task.CompletedTask;
        }

        public string GetSelectedWorkspaceSettingKey() => "test";
    }
}
