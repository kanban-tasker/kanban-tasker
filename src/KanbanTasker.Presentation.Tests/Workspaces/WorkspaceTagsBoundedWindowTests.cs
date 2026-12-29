using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class WorkspaceTagsPagingTests
{
    [Fact]
    public async Task ThousandTagsRemainReachableBothDirectionsWithoutEvictingEditorDraft()
    {
        var session = new Session { WindowRead = (_, page, anchor, before) => Task.FromResult(TagWindow(page, anchor, before)) };
        using var model = new WorkspaceTagsViewModel(new Catalog(session), new Notifier());
        await model.InitializeAsync(7, "Workspace");
        model.Select(model.VisibleTags[0]);
        model.DraftName = "Unsent rename";
        var seen = new HashSet<int>();
        var reads = 0;
        while (true)
        {
            foreach (var tag in model.VisibleTags) seen.Add(tag.Id);
            Assert.InRange(model.VisibleTags.Count, 1, 300);
            Assert.True(++reads < 30);
            if (!model.CanLoadMore) break;
            model.CaptureTagAnchor(model.VisibleTags[^1].Id);
            await model.LoadMoreAsync();
        }
        Assert.Equal(1000, seen.Count);
        Assert.DoesNotContain(model.VisibleTags, tag => tag.Id == 1);
        Assert.Equal(1, model.SelectedTag!.Id);
        Assert.Equal("Unsent rename", model.DraftName);
        seen.Clear();
        while (true)
        {
            foreach (var tag in model.VisibleTags) seen.Add(tag.Id);
            Assert.InRange(model.VisibleTags.Count, 1, 300);
            Assert.True(++reads < 55);
            if (!model.CanLoadPrevious) break;
            model.CaptureTagAnchor(model.VisibleTags[0].Id);
            await model.LoadPreviousAsync();
        }
        Assert.Equal(1000, seen.Count);
        Assert.Equal(1, model.VisibleTags[0].Id);
        Assert.Equal("300 of 1,000 matching tags", model.PageCountText);
        Assert.Equal("Unsent rename", model.DraftName);
    }

    [Fact]
    public async Task NewVisibleTagWhileReadIsHeldCannotBeEvicted()
    {
        var held = new TaskCompletionSource<PageDto<TaskTagDto>>();
        var hold = false;
        var session = new Session { WindowRead = (_, page, anchor, before) => hold ? held.Task : Task.FromResult(TagWindow(page, anchor, before)) };
        using var model = new WorkspaceTagsViewModel(new Catalog(session), new Notifier());
        await model.InitializeAsync(7, "Workspace");
        for (var index = 0; index < 5; index++) await model.LoadMoreAsync();
        model.CaptureTagAnchor(280);
        hold = true;
        var reading = model.LoadMoreAsync();
        model.CaptureTagAnchor(35);
        held.SetResult(TagWindow(new() { Cursor = "300", PageSize = 50 }, null, null));
        await reading;
        Assert.Equal(35, model.VisibleTagId);
        Assert.Equal(1, model.VisibleTags[0].Id);
        Assert.Equal(300, model.VisibleTags.Count);
    }

    [Fact]
    public async Task ConflictRebasesOnceAtCurrentVisibleTagWithoutChangingDraft()
    {
        var reads = 0;
        var session = new Session { WindowRead = (_, page, anchor, before) => ++reads == 2
            ? Task.FromException<PageDto<TaskTagDto>>(new KanbanApiException(HttpStatusCode.Conflict, "Changed", code: "paging_collection_changed"))
            : Task.FromResult(TagWindow(page, anchor, before)) };
        using var model = new WorkspaceTagsViewModel(new Catalog(session), new Notifier());
        await model.InitializeAsync(7, "Workspace");
        model.Select(model.VisibleTags[0]);
        model.DraftName = "Keep edit";
        model.CaptureTagAnchor(40);
        await model.LoadMoreAsync();
        Assert.Equal(3, reads);
        Assert.Equal(40, model.VisibleTags[0].Id);
        Assert.Equal("Keep edit", model.DraftName);
        Assert.False(model.HasError);
        Assert.True(model.HasEarlierTags);
    }

    [Fact]
    public async Task HeldOldQueryCannotPublishOrRecoverInReplacementQuery()
    {
        var held = new TaskCompletionSource<PageDto<TaskTagDto>>();
        var reads = 0;
        var session = new Session { WindowRead = (query, page, anchor, before) =>
        {
            reads++;
            if (query == "New query") return Task.FromResult(new PageDto<TaskTagDto>([Tag(800, "New query")], null, "v2", 1));
            return page.Cursor is not null ? held.Task : Task.FromResult(TagWindow(page, anchor, before));
        } };
        using var model = new WorkspaceTagsViewModel(new Catalog(session), new Notifier());
        await model.InitializeAsync(7, "Workspace");
        model.Select(model.VisibleTags[0]);
        model.DraftName = "Unsent rename";
        var reading = model.LoadMoreAsync();
        model.SearchText = "New query";
        held.SetException(new KanbanApiException(HttpStatusCode.Conflict, "Changed", code: "paging_collection_changed"));
        await reading;
        Assert.Equal(3, reads);
        Assert.Equal(800, Assert.Single(model.VisibleTags).Id);
        Assert.Equal("Unsent rename", model.DraftName);
        Assert.False(model.HasError);
    }

    [Fact]
    public async Task TransientReadKeepsCatalogAndIndependentDraft()
    {
        var session = new Session { WindowRead = (_, page, anchor, before) => page.Cursor is null
            ? Task.FromResult(TagWindow(page, anchor, before))
            : Task.FromException<PageDto<TaskTagDto>>(new KanbanApiException(HttpStatusCode.ServiceUnavailable, "Unavailable")) };
        using var model = new WorkspaceTagsViewModel(new Catalog(session), new Notifier());
        await model.InitializeAsync(7, "Workspace");
        model.Select(model.VisibleTags[0]);
        model.DraftName = "Keep edit";
        await model.LoadMoreAsync();
        Assert.Equal(50, model.VisibleTags.Count);
        Assert.Equal("Keep edit", model.DraftName);
        Assert.True(model.HasTagReadError);
        Assert.True(model.CanSave);
    }

    private static PageDto<TaskTagDto> TagWindow(PageRequest page, int? anchor, int? before)
    {
        var first = before.HasValue ? Math.Max(1, before.Value - page.PageSize)
            : page.Cursor is { } cursor ? int.Parse(cursor) + 1 : anchor ?? 1;
        var end = before.HasValue ? before.Value - 1 : Math.Min(1000, first + page.PageSize - 1);
        var rows = Enumerable.Range(first, Math.Max(0, end - first + 1)).Select(id => Tag(id, $"Tag {id:D4}")).ToArray();
        var next = before.HasValue ? first > 1 ? first.ToString() : null : end < 1000 ? end.ToString() : null;
        return new(rows, next, "v1", page.Cursor is null ? 1000 : null, IsAnchoredWindow: anchor.HasValue || before.HasValue);
    }
}
