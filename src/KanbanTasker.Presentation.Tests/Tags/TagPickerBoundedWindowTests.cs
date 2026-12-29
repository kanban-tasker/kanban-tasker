using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class TagPickerBoundedWindowTests
{
    [Fact]
    public async Task ThousandTagsRemainReachableBothDirectionsAndSelectionIsIndependent()
    {
        using var state = new TagPickerState();
        var owner = new Session();
        state.SetSelection(["Far"]);
        await state.RefreshAsync(owner, "");
        var seen = state.Pages.Items.Select(tag => tag.Id).ToHashSet();
        for (var index = 0; index < 60 && state.CanLoadMore; index++)
        {
            state.CaptureTagAnchor(state.Pages.Items[Math.Max(0, state.Pages.Items.Count - 25)].Id);
            await state.LoadMoreAsync();
            seen.UnionWith(state.Pages.Items.Select(tag => tag.Id));
            Assert.InRange(state.Pages.Items.Count, 1, 300);
            Assert.True(state.IsReady, state.Error);
        }
        Assert.Equal(1000, seen.Count);
        Assert.Equal(1000, state.Pages.Items.Last().Id);
        Assert.True(state.CanLoadPrevious);
        Assert.False(state.Pages.IsComplete);
        for (var index = 0; index < 60 && state.CanLoadPrevious; index++)
        {
            state.CaptureTagAnchor(state.Pages.Items[Math.Min(20, state.Pages.Items.Count - 1)].Id);
            await state.LoadPreviousAsync();
            Assert.InRange(state.Pages.Items.Count, 1, 300);
            Assert.True(state.IsReady, state.Error);
        }
        Assert.Equal(1, state.Pages.Items[0].Id);
        Assert.False(state.CanLoadPrevious);
        Assert.True(state.CanLoadMore);
        Assert.Equal(1, owner.SelectionReads);
        Assert.Equal("#ABCDEF", Assert.Single(state.SelectedTags).ColorHex);
        Assert.Equal(1500, Assert.Single(state.SelectedTags).Id);
        Assert.All(owner.Requests, read => Assert.Equal(50, read.Page.PageSize));
    }

    [Fact]
    public async Task HeldForwardReadSamplesNewUpwardAnchorAndNeverEvictsIt()
    {
        using var state = new TagPickerState();
        var owner = new Session();
        await FillAsync(state, owner);
        state.CaptureTagAnchor(280);
        var held = new TaskCompletionSource<PageDto<TaskTagDto>>();
        owner.Hold = read => read.Page.Cursor == "f:301" ? held.Task : null;
        var pending = state.LoadMoreAsync();
        state.CaptureTagAnchor(5);
        held.SetResult(owner.Page(new(new() { Cursor = "f:301", PageSize = 50 })));
        await pending;
        Assert.Equal(5, state.VisibleTagId);
        Assert.Contains(state.Pages.Items, tag => tag.Id == 5);
        Assert.Equal(300, state.Pages.Items.Count);
        Assert.Equal(300, state.Pages.Items.Last().Id);
    }

    [Fact]
    public async Task ManyRefreshesBehindOneHeldReadCoalesceAndUseLatestViewport()
    {
        using var state = new TagPickerState();
        var owner = new Session();
        await FillAsync(state, owner);
        state.CaptureTagAnchor(280);
        var held = new TaskCompletionSource<PageDto<TaskTagDto>>();
        owner.Hold = read => read.Page.Cursor == "f:301" ? held.Task : null;
        var continuation = state.LoadMoreAsync();
        var before = owner.Requests.Count;
        var queued = Enumerable.Range(0, 20).Select(_ => state.RefreshAsync(owner, "")).ToArray();
        Assert.Equal(before, owner.Requests.Count);
        state.CaptureTagAnchor(5);
        held.SetResult(owner.Page(new(new() { Cursor = "f:301", PageSize = 50 })));
        await Task.WhenAll(queued.Append(continuation)).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, owner.SelectionReads);
        Assert.Contains(owner.Requests.Skip(before), read => read.Anchor == 5);
        Assert.Equal(5, state.Pages.Items[0].Id);
        Assert.Equal(5, state.VisibleTagId);
        Assert.InRange(state.Pages.Items.Count, 1, 300);
    }

    [Fact]
    public async Task HeldRefreshVetoesOldSuffixAndQueuesOneLatestAnchorRead()
    {
        using var state = new TagPickerState();
        var owner = new Session();
        await FillAsync(state, owner);
        state.CaptureTagAnchor(250);
        var held = new TaskCompletionSource<PageDto<TaskTagDto>>();
        owner.Hold = read => read.Anchor == 250 && read.Page.Cursor is null ? held.Task : null;
        var pending = state.RefreshAsync(owner, "");
        state.CaptureTagAnchor(10);
        held.SetResult(owner.Page(new(new() { PageSize = 50 }, Anchor: 250)));
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(10, state.Pages.Items[0].Id);
        Assert.Equal(10, state.VisibleTagId);
        Assert.Equal(3, owner.SelectionReads);
    }

    [Theory]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task MissingAnchorWithFailedAuthorityProofRetiresRowsAndColors(int status)
    {
        using var state = new TagPickerState();
        var owner = new Session();
        state.SetSelection(["Far"]);
        await state.RefreshAsync(owner, "");
        state.CaptureTagAnchor(10);
        var failedSeek = false;
        owner.Hold = read =>
        {
            if (read.Anchor == 10) { failedSeek = true; return Task.FromException<PageDto<TaskTagDto>>(Denied(404)); }
            return failedSeek ? Task.FromException<PageDto<TaskTagDto>>(Denied(status)) : null;
        };
        await state.RefreshAsync(owner, "");
        Assert.True(state.IsAccessDenied);
        Assert.Empty(state.Pages.Items);
        Assert.Empty(state.SelectedTags);
        Assert.Equal("Far", Assert.Single(state.SelectedNames));
        Assert.False(await state.ApplyAsync());
    }

    [Fact]
    public async Task ProvenMissingAnchorRebasesOnceWithoutReplayingWrites()
    {
        using var state = new TagPickerState();
        var owner = new Session();
        state.SetSelection(["Far"]);
        await state.RefreshAsync(owner, "");
        state.CaptureTagAnchor(10);
        owner.Hold = read => read.Anchor == 10 ? Task.FromException<PageDto<TaskTagDto>>(Denied(404)) : null;
        var start = owner.Requests.Count;
        await state.RefreshAsync(owner, "");
        Assert.True(state.IsReady, state.Error);
        Assert.Null(state.VisibleTagId);
        Assert.Equal(3, owner.Requests.Count - start); // seek, bounded proof, unanchored rebase
        Assert.Equal("#ABCDEF", Assert.Single(state.SelectedTags).ColorHex);
        Assert.Equal(0, owner.Saves);
    }

    [Fact]
    public async Task OrdinaryTransientRetainsCoherentDiscoveryAndExactColors()
    {
        using var state = new TagPickerState();
        var owner = new Session();
        state.SetSelection(["Far"]);
        await state.RefreshAsync(owner, "");
        var original = state.Pages.Items.ToArray();
        owner.Hold = _ => Task.FromException<PageDto<TaskTagDto>>(Denied(503));
        await state.RefreshAsync(owner, "");
        Assert.Equal(original, state.Pages.Items);
        Assert.Equal("#ABCDEF", Assert.Single(state.SelectedTags).ColorHex);
        Assert.False(state.IsAccessDenied);
        Assert.False(state.IsReady);
    }

    [Fact]
    public async Task NewQueryAndOwnerFenceLateRowsWhileOversizeSelectionPreservesDraft()
    {
        using var state = new TagPickerState();
        var owner = new Session();
        state.SetSelection(["Far"]);
        await state.RefreshAsync(owner, "");
        Assert.Throws<ArgumentException>(() => state.SetSelection([new string('x', 2001)]));
        Assert.Equal("Far", Assert.Single(state.SelectedNames));
        var held = new TaskCompletionSource<PageDto<TaskTagDto>>();
        owner.Hold = _ => held.Task;
        var old = state.LoadMoreAsync();
        var next = new Session { Version = "v2" };
        await state.RefreshAsync(next, "different");
        held.SetResult(owner.Page(new(new() { PageSize = 50, Cursor = "f:51" })));
        await old.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("v2", state.Pages.CollectionVersion);
        Assert.Equal("different", Assert.Single(next.Queries));
        Assert.True(state.IsReady);
        next.IsCurrent = false;
        await state.LoadMoreAsync();
        Assert.Empty(state.Pages.Items);
        Assert.Empty(state.SelectedTags);
        Assert.Equal("Far", Assert.Single(state.SelectedNames));
    }

    [Fact]
    public async Task HeldSelectionReadsLatestNamesAndApplyDoesNotSendOldIntent()
    {
        using var state = new TagPickerState();
        var owner = new Session();
        var held = new TaskCompletionSource<TagSelectionDto>();
        owner.HoldSelection = _ => owner.SelectionReads == 1 ? held.Task : null;
        var pending = state.RefreshAsync(owner, "");
        state.SetSelection(["Far"]);
        held.SetResult(new("v1", []));
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Far", Assert.Single(state.SelectedTags).Name);
        var applyHeld = new TaskCompletionSource<TagSelectionDto>();
        owner.HoldSelection = _ => applyHeld.Task;
        var apply = state.ApplyAsync();
        state.SetSelection([]);
        applyHeld.SetResult(new("v1", [new("Far", null)]));
        Assert.False(await apply);
        Assert.Equal(0, owner.Saves);
        Assert.Empty(state.SelectedNames);
    }

    [Fact]
    public async Task ContinuationConflictRebasesExactSelectionAndWindowOnce()
    {
        using var state = new TagPickerState();
        var owner = new Session();
        state.SetSelection(["Far"]);
        await state.RefreshAsync(owner, "");
        state.CaptureTagAnchor(10);
        owner.Hold = read =>
        {
            if (read.Page.Cursor is null) return null;
            owner.Version = "v2";
            return Task.FromException<PageDto<TaskTagDto>>(new KanbanApiException(HttpStatusCode.Conflict,
                "Changed", "paging_collection_changed"));
        };
        await state.LoadMoreAsync();
        Assert.True(state.IsReady, state.Error);
        Assert.Equal("v2", state.Pages.CollectionVersion);
        Assert.Equal(10, state.Pages.Items[0].Id);
        Assert.Equal(2, owner.SelectionReads);
        Assert.Equal(3, owner.Requests.Count);
        Assert.Equal(0, owner.Saves);
    }

    [Fact]
    public async Task RepeatedConflictDoesNotLoopOrPublishMismatchedColors()
    {
        using var state = new TagPickerState();
        var owner = new Session();
        await state.RefreshAsync(owner, "");
        var before = owner.Requests.Count;
        owner.Hold = _ => Task.FromException<PageDto<TaskTagDto>>(new KanbanApiException(HttpStatusCode.Conflict,
            "Changed", "paging_collection_changed"));
        await state.LoadMoreAsync();
        Assert.Equal(2, owner.Requests.Count - before);
        Assert.False(state.IsReady);
        Assert.Equal(50, state.Pages.Items.Count);
        Assert.False(state.IsAccessDenied);
    }

    [Fact]
    public async Task ShortPageRefreshHasSixReadBudgetWithoutDiscardingPriorRows()
    {
        using var state = new TagPickerState();
        var owner = new Session();
        await FillAsync(state, owner);
        var before = owner.Requests.Count;
        owner.Hold = read =>
        {
            var id = read.Page.Cursor is null ? 1 : int.Parse(read.Page.Cursor[2..]);
            return Task.FromResult(new PageDto<TaskTagDto>([Tag(id)], $"f:{id + 1}", "v1", 1000));
        };
        await state.RefreshAsync(owner, "");
        Assert.Equal(6, owner.Requests.Count - before);
        Assert.Equal(300, state.Pages.Items.Count);
        Assert.False(state.IsReady);
        Assert.False(state.IsAccessDenied);
    }

    [Fact]
    public async Task FieldLimitRejectsAdditionalSelectionWithoutChangingValidNames()
    {
        using var state = new TagPickerState();
        var names = Enumerable.Range(1, 19).Select(id => $"{id:D2}" + new string('x', 98)).ToArray();
        state.SetSelection(names);
        await state.RefreshAsync(new Session(), "");
        Assert.Throws<ArgumentException>(() => state.SetDraftSelection(new string('y', 100), true));
        Assert.Equal(names, state.SelectedNames);
        Assert.True(state.IsReady);
    }

    [Fact]
    public async Task DisposeRetiresHeldReadAndQueuedRefreshWithoutLatePublication()
    {
        var state = new TagPickerState();
        var owner = new Session();
        state.SetSelection(["Far"]);
        await state.RefreshAsync(owner, "");
        var held = new TaskCompletionSource<PageDto<TaskTagDto>>();
        owner.Hold = _ => held.Task;
        var pending = state.LoadMoreAsync();
        var queued = state.RefreshAsync(owner, "");
        state.Dispose();
        held.SetResult(owner.Page(new(new() { PageSize = 50, Cursor = "f:51" })));
        await Task.WhenAll(pending, queued).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(state.Pages.Items);
        Assert.Empty(state.SelectedTags);
        Assert.Equal(1, owner.SelectionReads);
        Assert.False(state.IsReady);
    }

    [Theory]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task FreshDiscoveryProofDoesNotReplaceMissingExactSelectionAuthority(int status)
    {
        using var state = new TagPickerState();
        var owner = new Session();
        state.SetSelection(["Far"]);
        await state.RefreshAsync(owner, "");
        state.CaptureTagAnchor(10);
        owner.Hold = read => read.Anchor == 10 ? Task.FromException<PageDto<TaskTagDto>>(Denied(404)) : null;
        owner.HoldSelection = _ => owner.SelectionReads >= 3 ? Task.FromException<TagSelectionDto>(Denied(status)) : null;
        await state.RefreshAsync(owner, "");
        Assert.True(state.IsAccessDenied);
        Assert.Empty(state.Pages.Items);
        Assert.Empty(state.SelectedTags);
        Assert.Equal("Far", Assert.Single(state.SelectedNames));
    }

    [Theory]
    [InlineData(401, false)]
    [InlineData(402, false)]
    [InlineData(403, false)]
    [InlineData(404, false)]
    [InlineData(401, true)]
    [InlineData(402, true)]
    [InlineData(403, true)]
    [InlineData(404, true)]
    public async Task HeldApplyDenialRetiresSameAuthorityDespiteNewerSelection(int status, bool holdSave)
    {
        using var state = new TagPickerState();
        var owner = new Session();
        state.SetSelection(holdSave ? ["Needs creation"] : ["Far"]);
        await state.RefreshAsync(owner, "");
        var held = new TaskCompletionSource<TagSelectionDto>();
        var saved = new TaskCompletionSource<TaskTagDto>();
        if (holdSave) owner.HoldSave = _ => saved.Task;
        else owner.HoldSelection = _ => held.Task;
        var applying = state.ApplyAsync();
        state.SetSelection(["New draft"]);
        if (holdSave) saved.SetException(Denied(status));
        else held.SetException(Denied(status));
        Assert.False(await applying);
        Assert.True(state.IsAccessDenied);
        Assert.Empty(state.Pages.Items);
        Assert.Empty(state.SelectedTags);
        Assert.Equal("New draft", Assert.Single(state.SelectedNames));
        Assert.False(state.IsReady);
        Assert.Equal(holdSave ? 1 : 0, owner.Saves);
    }

    [Fact]
    public async Task OldApplyDenialCannotRetireReplacementOwnersRowsOrColors()
    {
        using var state = new TagPickerState();
        var owner = new Session();
        state.SetSelection(["Far"]);
        await state.RefreshAsync(owner, "");
        var held = new TaskCompletionSource<TagSelectionDto>();
        owner.HoldSelection = _ => held.Task;
        var applying = state.ApplyAsync();
        var next = new Session { Version = "v2" };
        await state.RefreshAsync(next, "other");
        held.SetException(Denied(403));
        Assert.False(await applying);
        Assert.True(state.IsReady, state.Error);
        Assert.False(state.IsAccessDenied);
        Assert.Equal("v2", state.Pages.CollectionVersion);
        Assert.Equal(50, state.Pages.Items.Count);
        Assert.Equal("#ABCDEF", Assert.Single(state.SelectedTags).ColorHex);
    }

    [Fact]
    public async Task IdleDisposedStateCannotReadApplyOrCreateWithRetainedCurrentSession()
    {
        var state = new TagPickerState();
        var owner = new Session();
        await state.RefreshAsync(owner, "");
        state.SetDraftSelection("Needs creation", true);
        var reads = owner.Requests.Count;
        var selections = owner.SelectionReads;
        Assert.True(state.IsReady);
        state.Dispose();
        Assert.True(owner.IsCurrent);
        Assert.False(state.IsReady);
        Assert.False(state.IsLoading);
        Assert.False(await state.ApplyAsync());
        await state.LoadMoreAsync();
        await state.LoadPreviousAsync();
        Assert.Equal(reads, owner.Requests.Count);
        Assert.Equal(selections, owner.SelectionReads);
        Assert.Equal(0, owner.Saves);
        Assert.Empty(state.Pages.Items);
        Assert.Empty(state.SelectedTags);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyOwnerLossRetiresResolvedColorsWhilePreservingLatestNames(bool heldSave)
    {
        using var state = new TagPickerState();
        var owner = new Session();
        state.SetSelection(heldSave ? ["Needs creation"] : ["Far"]);
        await state.RefreshAsync(owner, "");
        var held = new TaskCompletionSource<TagSelectionDto>();
        var saved = new TaskCompletionSource<TaskTagDto>();
        if (heldSave) owner.HoldSave = _ => saved.Task;
        else owner.HoldSelection = _ => held.Task;
        var applying = state.ApplyAsync();
        state.SetSelection(["Latest draft"]);
        owner.IsCurrent = false;
        if (heldSave) saved.SetResult(Tag(1500));
        else held.SetResult(new("v1", [new("Far", Tag(1500))]));
        Assert.False(await applying);
        Assert.True(state.IsAccessDenied);
        Assert.Empty(state.Pages.Items);
        Assert.Empty(state.SelectedTags);
        Assert.Equal("Latest draft", Assert.Single(state.SelectedNames));
        Assert.False(state.IsReady);
        Assert.Equal(heldSave ? 1 : 0, owner.Saves);
    }

    [Fact]
    public async Task CanceledApplyDoesNotStartProviderReadsAndOwnerLostBeforeActionRetiresColors()
    {
        using var state = new TagPickerState();
        var owner = new Session();
        state.SetSelection(["Far"]);
        await state.RefreshAsync(owner, "");
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.False(await state.ApplyAsync(canceled.Token));
        Assert.Equal(1, owner.SelectionReads);
        Assert.True(state.IsReady);
        owner.IsCurrent = false;
        state.SetDraftSelection("New", true);
        Assert.Empty(state.Pages.Items);
        Assert.Empty(state.SelectedTags);
        Assert.Equal("Far", Assert.Single(state.SelectedNames));
        Assert.False(await state.ApplyAsync());
        Assert.Equal(1, owner.SelectionReads);
    }

    private static async Task FillAsync(TagPickerState state, Session owner)
    {
        await state.RefreshAsync(owner, "");
        for (var index = 0; index < 5; index++) await state.LoadMoreAsync();
        Assert.Equal(300, state.Pages.Items.Count);
    }

    private static KanbanApiException Denied(int status) => new((HttpStatusCode)status,
        "Unavailable", code: "paging_resource_not_found");
    private static TaskTagDto Tag(int id) => new() { Id = id, WorkspaceId = 1,
        Name = id == 1500 ? "Far" : $"Tag {id:D4}", ColorHex = "#ABCDEF" };
    private sealed record Read(PageRequest Page, int? Anchor = null, int? Before = null);

    private sealed class Session : IClientTagCatalogSession
    {
        public int WorkspaceId => 1;
        public bool IsCurrent { get; set; } = true;
        public string Version { get; set; } = "v1";
        public List<Read> Requests { get; } = [];
        public HashSet<string> Queries { get; } = [];
        public int SelectionReads { get; private set; }
        public int Saves { get; private set; }
        public Func<Read, Task<PageDto<TaskTagDto>>?>? Hold { get; set; }
        public Func<string, Task<TagSelectionDto>?>? HoldSelection { get; set; }
        public Func<TaskTagDto, Task<TaskTagDto>>? HoldSave { get; set; }
        public Task<PageDto<TaskTagDto>> ReadPageAsync(string query, PageRequest page, CancellationToken token,
            int? anchorTagId = null, int? beforeTagId = null)
        {
            var read = new Read(page, anchorTagId, beforeTagId);
            Requests.Add(read);
            Queries.Add(query);
            return Hold?.Invoke(read) ?? Task.FromResult(Page(read));
        }
        public PageDto<TaskTagDto> Page(Read read)
        {
            var before = read.Before;
            var start = read.Page.Cursor is { } cursor ? int.Parse(cursor[2..])
                : before.HasValue ? Math.Max(1, before.Value - 50) : read.Anchor ?? 1;
            var end = before.HasValue ? before.Value - 1 : 1000;
            var rows = Enumerable.Range(start, Math.Max(0, Math.Min(50, end - start + 1))).Select(Tag).ToArray();
            var next = before.HasValue ? start > 1 ? $"b:{Math.Max(1, start - 50)}" : null
                : rows.LastOrDefault()?.Id < 1000 ? $"f:{start + rows.Length}" : null;
            return new(rows, next, Version, read.Page.Cursor is null ? 1000 : null)
                { IsAnchoredWindow = read.Anchor.HasValue || before.HasValue };
        }
        public Task<TagSelectionDto> ReadSelectionAsync(string names, CancellationToken token)
        {
            SelectionReads++;
            return HoldSelection?.Invoke(names) ?? Task.FromResult(new TagSelectionDto(Version,
                names.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(name => new SelectedTagDto(name,
                    name == "Far" ? Tag(1500) : null)).ToArray()));
        }
        public Task<TaskTagDto> SaveAsync(TaskTagDto tag, CancellationToken token)
        { Saves++; return HoldSave?.Invoke(tag) ?? Task.FromResult(tag); }
        public Task DeleteAsync(int id, CancellationToken token) => throw new NotSupportedException();
        public void Dispose() => IsCurrent = false;
    }
}
