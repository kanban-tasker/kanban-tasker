using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class ReversibleWindowRecoveryTests
{
    [Fact]
    public async Task ChangedContinuationRecoversLatestVisibleIdentityInExactlyOnePage()
    {
        using var window = new ReversibleTaskWindowCollection<WorkspaceDto>(row => row.Id);
        var held = new TaskCompletionSource<PageDto<WorkspaceDto>>();
        var reads = new List<TaskWindowRead>();
        var visible = 40;
        window.Reset((read, _) =>
        {
            reads.Add(read);
            return read.Cursor is not null ? held.Task : Task.FromResult(Page(read.AnchorTaskId ?? 1, reads.Count == 1 ? "v1" : "v2"));
        }, () => true, () => new(visible, new HashSet<int>()));
        await window.LoadMoreAsync();
        var pending = window.LoadMoreAsync();
        visible = 5;
        held.SetException(Changed());
        await pending;
        await window.RecoverChangedWindowAsync();
        Assert.Equal(3, reads.Count);
        Assert.Equal(5, reads[^1].AnchorTaskId);
        Assert.Null(reads[^1].Cursor);
        Assert.Equal(50, window.Items.Count);
        Assert.Equal(5, window.Items[0].Id);
        Assert.Equal("v2", window.CollectionVersion);
        Assert.False(window.HasError);
    }

    [Fact]
    public async Task SecondChangedRevisionRemainsVisibleWithoutARecoveryLoop()
    {
        using var window = new ReversibleTaskWindowCollection<WorkspaceDto>(row => row.Id);
        var reads = 0;
        window.Reset((_, _) => ++reads == 1 ? Task.FromResult(Page(1, "v1")) : throw Changed(),
            () => true, () => new(20, new HashSet<int>()));
        await window.LoadMoreAsync();
        await window.LoadMoreAsync();
        await window.RecoverChangedWindowAsync();
        Assert.Equal(3, reads);
        Assert.True(window.RequiresRefresh);
        Assert.Equal("v1", window.CollectionVersion);
        Assert.Equal(50, window.Items.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task DenialCooldownAndTransientFailureNeverEnterRevisionRecovery(HttpStatusCode status)
    {
        using var window = new ReversibleTaskWindowCollection<WorkspaceDto>(row => row.Id);
        var reads = 0;
        window.Reset((_, _) => ++reads == 1 ? Task.FromResult(Page(1, "v1")) : throw new KanbanApiException(status, "Private details"),
            () => true, () => new(20, new HashSet<int>()));
        await window.LoadMoreAsync();
        await window.LoadMoreAsync();
        await window.RecoverChangedWindowAsync();
        Assert.Equal(2, reads);
        Assert.Equal(status == HttpStatusCode.Forbidden ? 0 : 50, window.Items.Count);
        Assert.DoesNotContain("Private", window.Error);
    }

    [Fact]
    public async Task OwnerLossAndDisposalPreventAnAdditionalRecoveryRead()
    {
        using var window = new ReversibleTaskWindowCollection<WorkspaceDto>(row => row.Id);
        var reads = 0;
        var owner = true;
        window.Reset((_, _) => ++reads == 1 ? Task.FromResult(Page(1, "v1")) : throw Changed(),
            () => owner, () => new(20, new HashSet<int>()));
        await window.LoadMoreAsync();
        await window.LoadMoreAsync();
        owner = false;
        await window.RecoverChangedWindowAsync();
        owner = true;
        window.Dispose();
        await window.RecoverChangedWindowAsync();
        Assert.Equal(2, reads);
    }

    private static KanbanApiException Changed() => new(HttpStatusCode.Conflict, "Changed", "paging_collection_changed");

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ChangedWindowRetainsRefreshRequirementThroughHeldOrFailedPublication(bool transient)
    {
        using var window = new ReversibleTaskWindowCollection<WorkspaceDto>(row => row.Id);
        var held = new TaskCompletionSource<PageDto<WorkspaceDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        window.Reset((_, _) => ++reads switch
        { 1 => Task.FromResult(Page(1, "v1")), 2 => throw Changed(), 3 => held.Task, _ => Task.FromResult(Page(20, "v2")) },
            () => true, () => new(20, new HashSet<int>()));
        await window.LoadMoreAsync(); await window.LoadMoreAsync();
        var publication = typeof(ReversibleTaskWindowCollection<WorkspaceDto>).GetProperty("AcceptPublication",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(publication);
        publication.SetValue(window, (Func<IReadOnlyList<WorkspaceDto>, bool>)(_ => false));
        var recovery = window.RecoverChangedWindowAsync();
        Assert.True(window.IsLoading); Assert.True(window.RequiresRefresh);
        Assert.False(window.CanLoadMore); Assert.False(window.CanLoadPrevious);
        if (transient) held.SetException(new KanbanApiException(HttpStatusCode.ServiceUnavailable, "Unavailable"));
        else held.SetResult(Page(20, "v2"));
        await recovery.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(window.RequiresRefresh); Assert.False(window.CanLoadMore);
        Assert.Equal("v1", window.CollectionVersion); Assert.Equal(50, window.Items.Count);
        var blockedReads = reads; await window.LoadMoreAsync(); Assert.Equal(blockedReads, reads);
        publication.SetValue(window, (Func<IReadOnlyList<WorkspaceDto>, bool>)(_ => true));
        await window.RefreshFromAsync(20, refillRetained: false);
        Assert.False(window.RequiresRefresh); Assert.Equal("v2", window.CollectionVersion);
        Assert.Equal(20, window.Items[0].Id); Assert.True(window.CanLoadMore);
        window.Reset((_, _) => Task.FromResult(Page(1, "v3")), () => true, () => null);
        Assert.False(window.RequiresRefresh); await window.LoadMoreAsync(); Assert.Equal("v3", window.CollectionVersion);
    }

    [Fact]
    public async Task OrdinaryRefreshTransientDoesNotInventAChangedRevisionRequirement()
    {
        using var window = new ReversibleTaskWindowCollection<WorkspaceDto>(row => row.Id);
        var reads = 0;
        window.Reset((_, _) => ++reads == 1 ? Task.FromResult(Page(1, "v1"))
            : throw new KanbanApiException(HttpStatusCode.ServiceUnavailable, "Unavailable"), () => true, () => null);
        await window.LoadMoreAsync(); await window.RefreshAsync();
        Assert.False(window.RequiresRefresh); Assert.Equal("v1", window.CollectionVersion);
        Assert.Equal(50, window.Items.Count); Assert.True(window.HasError);
    }
    private static PageDto<WorkspaceDto> Page(int start, string version) => new(
        Enumerable.Range(start, 50).Select(id => new WorkspaceDto { Id = id }).ToArray(), "next", version, 1000,
        IsAnchoredWindow: start != 1);
}
