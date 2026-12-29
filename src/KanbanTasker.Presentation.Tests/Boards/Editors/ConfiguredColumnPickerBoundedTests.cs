using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class ConfiguredColumnPickerBoundedTests
{
    private static readonly ConfiguredColumnPickerOwner Owner = new(3, 9, new(7, 1));

    [Fact]
    public async Task ThousandColumnsReachBothEndsWithinThreeHundredAndKeepOffPageSelection()
    {
        using var picker = new ConfiguredColumnPicker();
        var source = new Source();
        await Reset(picker, source);
        Assert.Equal(999, picker.SelectedColumn?.Id);
        Assert.DoesNotContain(picker.Window.Items, row => row.Id == 999);
        for (var iteration = 0; picker.CanLoadMore && iteration < 30; iteration++)
        {
            picker.CaptureViewport(picker.Window.Items.Last().Id);
            await picker.LoadMoreAsync();
            Assert.InRange(picker.Window.Items.Count, 1, 300);
            Assert.InRange(picker.Names.Count, 1, 301);
        }
        Assert.Equal(1000, picker.Window.Items.Last().Id);
        Assert.False(picker.Window.IsComplete);
        for (var iteration = 0; picker.CanLoadPrevious && iteration < 30; iteration++)
        {
            picker.CaptureViewport(picker.Window.Items.First().Id);
            await picker.LoadPreviousAsync();
            Assert.InRange(picker.Window.Items.Count, 1, 300);
        }
        Assert.Equal(1, picker.Window.Items.First().Id);
        Assert.False(picker.CanLoadPrevious);
        Assert.Equal(999, picker.SelectedColumn?.Id);
        Assert.True(picker.CanUseSelection("Column 999"));
        Assert.Contains(source.Reads, read => read.BeforeTaskId.HasValue);
    }

    [Fact]
    public async Task SameQueryRefreshPreservesLatestVisibleAndIndependentSelectedId()
    {
        using var picker = new ConfiguredColumnPicker();
        var source = new Source();
        await Reset(picker, source);
        for (var index = 0; index < 6; index++)
        { picker.CaptureViewport(picker.Window.Items.Last().Id); await picker.LoadMoreAsync(); }
        picker.CaptureViewport(250);
        await Reset(picker, source);
        Assert.Equal(250, picker.VisibleColumnId);
        Assert.Contains(picker.Window.Items, row => row.Id == 250);
        Assert.Equal(999, picker.SelectedColumn?.Id);
        Assert.Contains(999, source.SelectedIds);
    }

    [Fact]
    public async Task DuplicateLabelsKeepExplicitRealIdAcrossSearchAndRefresh()
    {
        using var picker = new ConfiguredColumnPicker();
        var source = new Source { Duplicate = true, Selected = 1 };
        await Reset(picker, source);
        Assert.True(picker.TrySelect(picker.Window.Items[1]));
        Assert.Equal(2, picker.SelectedColumn?.Id);
        await Reset(picker, source, "Same");
        Assert.Equal(2, picker.SelectedColumn?.Id);
        Assert.Equal("Same", picker.SelectedName);
        Assert.True(picker.IsReady);
        Assert.Equal(2, Assert.Single(source.SelectedIds));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WrongSelectedIdOrDefaultIdentityCannotAuthorizeOldLabel(bool wrongId)
    {
        using var picker = new ConfiguredColumnPicker();
        var source = new Source { Duplicate = true, Selected = 1 };
        await Reset(picker, source);
        Assert.True(picker.TrySelect(picker.Window.Items[1]));
        source.ById = id => wrongId ? new(source.Row(1), "Same", "v1", source.Row(1))
            : new(source.Row(id), "Same", "v1", source.Row(3));
        await Reset(picker, source, "Same");
        Assert.False(picker.CanUseSelection("Same"));
        Assert.NotEmpty(picker.Error);
    }

    [Fact]
    public async Task NewOwnerRetiresRowsAndScalarBeforeHeldProofAndRejectsOldCompletion()
    {
        using var picker = new ConfiguredColumnPicker();
        var source = new Source();
        await Reset(picker, source);
        var old = new TaskCompletionSource<ConfiguredColumnSelectionDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var previous = picker.ResetBoundedAsync(Owner, "", picker.SelectedName, source.Read, (_, _) => old.Task, () => true);
        var held = new TaskCompletionSource<ConfiguredColumnSelectionDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var next = picker.ResetBoundedAsync(Owner with { Account = new(8, 2) }, "", "New", source.Read, (_, _) => held.Task, () => true);
        Assert.Empty(picker.Window.Items);
        Assert.Null(picker.SelectedColumn);
        Assert.False(picker.IsReady);
        old.SetResult(source.Selection());
        await previous.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(picker.Window.Items);
        held.SetResult(new(source.Row(5), "Column 1", "v1", source.Row(1)));
        await next.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(5, picker.SelectedColumn?.Id);
    }

    [Fact]
    public async Task HeldProofCannotOverwriteNewerNameIntent()
    {
        using var picker = new ConfiguredColumnPicker();
        var source = new Source();
        await Reset(picker, source);
        var held = new TaskCompletionSource<ConfiguredColumnSelectionDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var loading = picker.ResetBoundedAsync(Owner, "", picker.SelectedName, source.Read, (_, _) => held.Task, () => true);
        picker.SelectedName = "Unsent new choice";
        held.SetResult(source.Selection());
        await loading.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Unsent new choice", picker.SelectedName);
        Assert.False(picker.IsReady);
    }

    [Theory]
    [InlineData(401)] [InlineData(402)] [InlineData(403)] [InlineData(404)]
    public async Task HeldDeniedProofRetiresAuthorityDespiteNewerSelectionIntent(int status)
    {
        using var picker = new ConfiguredColumnPicker();
        var source = new Source();
        await Reset(picker, source);
        var held = new TaskCompletionSource<ConfiguredColumnSelectionDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var loading = picker.ResetBoundedAsync(Owner, "", picker.SelectedName, source.Read, (_, _) => held.Task, () => true);
        picker.SelectedName = "New draft name";
        held.SetException(new KanbanApiException((HttpStatusCode)status, "Denied"));
        await loading.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(picker.Window.Items);
        Assert.Null(picker.SelectedColumn);
        Assert.False(picker.IsReady);
    }

    [Fact]
    public async Task TransientReadKeepsRowsButDoesNotEnableUnprovedSelection()
    {
        using var picker = new ConfiguredColumnPicker();
        var source = new Source();
        await Reset(picker, source);
        var retained = picker.Window.Items.ToArray();
        source.Failure = new KanbanApiException(HttpStatusCode.ServiceUnavailable, "Unavailable");
        await picker.LoadMoreAsync();
        Assert.Equal(retained, picker.Window.Items);
        Assert.False(picker.IsReady);
        source.Failure = null;
        await Reset(picker, source);
        Assert.True(picker.IsReady);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task MissingBeforeAnchorRequiresFreshIndependentAuthorityProof(bool denied)
    {
        using var picker = new ConfiguredColumnPicker();
        var source = new Source();
        await Reset(picker, source);
        for (var index = 0; index < 6; index++)
        { picker.CaptureViewport(picker.Window.Items.Last().Id); await picker.LoadMoreAsync(); }
        source.MissingBefore = true;
        source.SelectionDenied = denied;
        await picker.LoadPreviousAsync();
        if (denied) { Assert.Empty(picker.Window.Items); Assert.False(picker.IsReady); }
        else { Assert.Equal(1, picker.Window.Items.First().Id); Assert.True(picker.IsReady); }
        Assert.Equal(denied ? 8 : 9, source.Reads.Count);
    }

    [Fact]
    public async Task HeldForwardReadCannotEvictNewlyVisibleEarlierRow()
    {
        using var picker = new ConfiguredColumnPicker();
        var source = new Source();
        await Reset(picker, source);
        for (var index = 0; index < 5; index++)
        { picker.CaptureViewport(picker.Window.Items.Last().Id); await picker.LoadMoreAsync(); }
        var held = new TaskCompletionSource<PageDto<ConfiguredColumnDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Hold = held;
        picker.CaptureViewport(300);
        var loading = picker.LoadMoreAsync();
        picker.CaptureViewport(1);
        held.SetResult(source.Page(new("300")));
        await loading.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, picker.VisibleColumnId);
        Assert.Contains(picker.Window.Items, row => row.Id == 1);
        Assert.InRange(picker.Window.Items.Count, 1, 300);
    }

    [Fact]
    public async Task IdleDisposeAndLostOwnerCannotReadOrAuthorize()
    {
        var picker = new ConfiguredColumnPicker();
        var source = new Source();
        await Reset(picker, source);
        picker.Dispose();
        var reads = source.Reads.Count;
        await picker.LoadMoreAsync();
        await Reset(picker, source);
        Assert.False(picker.IsReady);
        Assert.Empty(picker.Window.Items);
        Assert.Equal(reads, source.Reads.Count);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task RevisionMismatchRebasesOnceOrKeepsWritesDisabled(bool persists)
    {
        using var picker = new ConfiguredColumnPicker();
        var reads = 0;
        var proofs = 0;
        await picker.ResetBoundedAsync(Owner, "", "Selected", (_, _, _) =>
        {
            reads++;
            return Task.FromResult(new PageDto<ConfiguredColumnDto>([new(1, 9, "Selected", 0)], null, "v2", 1));
        }, (_, _) =>
        {
            proofs++;
            return Task.FromResult(new ConfiguredColumnSelectionDto(new(1, 9, "Selected", 0), "Selected",
                proofs == 1 || persists ? "v1" : "v2", new(1, 9, "Selected", 0)));
        }, () => true);
        Assert.Equal(2, reads);
        Assert.Equal(2, proofs);
        Assert.Equal(!persists, picker.IsReady);
        Assert.Equal(persists, picker.Window.RequiresRefresh);
    }

    [Fact]
    public async Task HeldReadOwnerLossRetiresRowsAndProofWithoutLatePublication()
    {
        using var picker = new ConfiguredColumnPicker();
        var source = new Source();
        var current = true;
        await picker.ResetBoundedAsync(Owner, "", "Column 999", source.Read, (_, _) => Task.FromResult(source.Selection()), () => current);
        var held = new TaskCompletionSource<PageDto<ConfiguredColumnDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Hold = held;
        var loading = picker.LoadMoreAsync();
        current = false;
        held.SetResult(source.Page(new("50")));
        await loading.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(picker.Window.Items);
        Assert.Null(picker.SelectionVersion);
        Assert.Null(picker.SelectedColumn);
        Assert.False(picker.IsReady);
    }

    [Theory]
    [InlineData(429)] [InlineData(503)]
    public async Task AmbiguousAnchorNotFoundAndFailedAuthorityProofRetiresProtectedScalar(int status)
    {
        using var picker = new ConfiguredColumnPicker();
        var source = new Source();
        await Reset(picker, source);
        for (var index = 0; index < 6; index++)
        { picker.CaptureViewport(picker.Window.Items.Last().Id); await picker.LoadMoreAsync(); }
        source.MissingBefore = true;
        source.SelectionFailure = new KanbanApiException((HttpStatusCode)status, "Unavailable");
        await picker.LoadPreviousAsync();
        Assert.Empty(picker.Window.Items);
        Assert.Empty(picker.Names);
        Assert.Null(picker.SelectedColumn);
        Assert.Null(picker.SelectionVersion);
        Assert.True(picker.IsAccessDenied);
        Assert.False(picker.IsReady);
    }

    [Fact]
    public async Task UnownedInitialResetDoesNotStartProviderReads()
    {
        using var picker = new ConfiguredColumnPicker();
        var reads = 0;
        await picker.ResetBoundedAsync(Owner, "", "Draft", (_, _, _) => throw new InvalidOperationException(),
            (_, _) => { reads++; return Task.FromResult(new ConfiguredColumnSelectionDto(null, "Open", "v1")); }, () => false);
        Assert.Equal(0, reads);
        Assert.False(picker.IsReady);
    }

    [Fact]
    public async Task NewIntentDuringAmbiguousAnchorProofCannotKeepUnconfirmedProtectedMetadata()
    {
        using var picker = new ConfiguredColumnPicker();
        var source = new Source();
        await Reset(picker, source);
        for (var index = 0; index < 6; index++)
        { picker.CaptureViewport(picker.Window.Items.Last().Id); await picker.LoadMoreAsync(); }
        source.MissingBefore = true;
        var held = new TaskCompletionSource<ConfiguredColumnSelectionDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.SelectionHold = held.Task;
        var loading = picker.LoadPreviousAsync();
        picker.SelectedName = "A newer external draft label";
        held.SetResult(source.Selection());
        await loading.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(picker.Window.Items);
        Assert.Empty(picker.Names);
        Assert.Null(picker.SelectedColumn);
        Assert.True(picker.IsAccessDenied);
        Assert.False(picker.IsReady);
    }

    private static Task Reset(ConfiguredColumnPicker picker, Source source, string query = "") =>
        picker.ResetBoundedAsync(Owner, query, picker.SelectedName ?? source.Row(source.Selected).Name,
            source.Read, (_, _) => source.SelectionHold ?? (source.SelectionFailure is { } failure
                ? Task.FromException<ConfiguredColumnSelectionDto>(failure) : source.SelectionDenied
                ? Task.FromException<ConfiguredColumnSelectionDto>(new KanbanApiException(HttpStatusCode.NotFound, "Denied", "paging_resource_not_found"))
                : Task.FromResult(source.Selection())), () => true, (id, _) =>
                Task.FromResult(source.SelectId(id)));

    private sealed class Source
    {
        public List<TaskWindowRead> Reads { get; } = [];
        public List<int> SelectedIds { get; } = [];
        public int Selected { get; set; } = 999;
        public bool Duplicate { get; set; }
        public bool MissingBefore { get; set; }
        public bool SelectionDenied { get; set; }
        public Exception? Failure { get; set; }
        public Exception? SelectionFailure { get; set; }
        public Task<ConfiguredColumnSelectionDto>? SelectionHold { get; set; }
        public TaskCompletionSource<PageDto<ConfiguredColumnDto>>? Hold { get; set; }
        public Func<int, ConfiguredColumnSelectionDto>? ById { get; set; }
        public ConfiguredColumnDto Row(int id) => new(id, 9, Duplicate ? "Same" : $"Column {id}", id);
        public ConfiguredColumnSelectionDto Selection() => new(Row(Selected), Row(1).Name, "v1", Row(1));
        public ConfiguredColumnSelectionDto SelectId(int id)
        { SelectedIds.Add(id); return ById?.Invoke(id) ?? new(Row(id), Row(1).Name, "v1", Row(1)); }
        public Task<PageDto<ConfiguredColumnDto>> Read(string query, TaskWindowRead page, CancellationToken token)
        {
            Reads.Add(page);
            if (Hold is { } held) { Hold = null; return held.Task; }
            if (Failure is { } failure) return Task.FromException<PageDto<ConfiguredColumnDto>>(failure);
            if (MissingBefore && page.BeforeTaskId.HasValue)
                return Task.FromException<PageDto<ConfiguredColumnDto>>(new KanbanApiException(HttpStatusCode.NotFound, "Missing", "paging_resource_not_found"));
            return Task.FromResult(Page(page));
        }
        public PageDto<ConfiguredColumnDto> Page(TaskWindowRead page)
        {
            var offset = page.Cursor is { } cursor ? int.Parse(cursor)
                : page.BeforeTaskId is int before ? Math.Max(0, before - 51) : (page.AnchorTaskId ?? 1) - 1;
            var length = page.BeforeTaskId is int bound ? Math.Min(50, bound - 1 - offset) : Math.Min(50, 1000 - offset);
            var rows = Enumerable.Range(offset + 1, length).Select(Row).ToArray();
            var next = page.BeforeTaskId.HasValue ? offset > 0 ? Math.Max(0, offset - 50).ToString() : null
                : offset + length < 1000 ? (offset + length).ToString() : null;
            return new(rows, next, "v1", page.Cursor is null ? 1000 : null,
                IsAnchoredWindow: page.AnchorTaskId.HasValue || page.BeforeTaskId.HasValue);
        }
    }
}
