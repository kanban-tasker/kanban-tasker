using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class AiHistoryWindowTests
{
    [Theory]
    [InlineData(HttpStatusCode.PaymentRequired, true)]
    [InlineData(HttpStatusCode.Unauthorized, false)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    [InlineData(HttpStatusCode.NotFound, false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, false)]
    public async Task OnlyPlanRestrictionUsesNeutralHistoryState(HttpStatusCode status, bool restricted)
    {
        var fixture = new Fixture { Error = new KanbanApiException(status, "Read denied") };
        var window = fixture.Window();

        await window.LoadMoreAsync();

        Assert.Equal(restricted, window.IsPlanRestricted);
        Assert.Equal(!restricted, window.HasError);
        Assert.Empty(window.Items);
        if (status != HttpStatusCode.ServiceUnavailable)
        {
            Assert.True(window.IsAccessDenied);
            window.RetireAuthority();
            Assert.Equal(restricted, window.IsPlanRestricted);
            Assert.Equal(!restricted, window.HasError);
        }

        fixture.Error = null;
        await window.RefreshAsync();

        Assert.False(window.IsPlanRestricted);
        Assert.False(window.IsAccessDenied);
        Assert.False(window.HasError);
        Assert.Equal(50, window.Items.Count);
    }

    [Fact]
    public async Task EmptyHistoryIsCompleteAndNotAnErrorOrPlanRestriction()
    {
        var fixture = new Fixture { OverridePage = new([], null, "empty", 0) };
        var window = fixture.Window();

        await window.LoadMoreAsync();

        Assert.Empty(window.Items);
        Assert.True(window.IsComplete);
        Assert.False(window.HasError);
        Assert.False(window.IsPlanRestricted);
        Assert.False(window.RequiresRefresh);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnchorOnlySeekRejectsFakeProgressButAcceptsTrueEnd(bool claimsMore)
    {
        var fixture = new Fixture();
        var window = fixture.Window();
        await window.LoadMoreAsync();
        var retained = window.Items.Select(row => row.Id).ToArray();
        window.CancelPendingRead();
        fixture.OverridePage = new([window.Items.Last()], claimsMore ? "fake progress" : null,
            "v1", 1000, IsAnchoredWindow: true);
        var reads = fixture.Requests.Count;
        await window.LoadMoreAsync();
        Assert.Equal(reads + 1, fixture.Requests.Count);
        Assert.Equal(retained, window.Items.Select(row => row.Id));
        Assert.Equal(1000, window.TotalCount);
        Assert.Equal(claimsMore, window.HasError);
        Assert.Equal(claimsMore, window.HasMore);
        Assert.Equal("v1", window.CollectionVersion);
    }

    [Fact]
    public async Task ThousandInt64RowsTraverseBothDirectionsWithoutAccumulatingVisitedPages()
    {
        var fixture = new Fixture();
        var window = fixture.Window();
        await window.LoadMoreAsync();
        for (var index = 0; index < 30 && window.HasMore; index++)
        {
            fixture.Visible = window.Items.Last().Id;
            await window.LoadMoreAsync();
            Assert.InRange(window.Items.Count, 1, 300);
        }
        Assert.False(window.HasMore);
        Assert.Equal(1000, window.TotalCount);
        Assert.Equal(Fixture.BaseId + 1, window.Items.Last().Id);
        for (var index = 0; index < 30 && window.HasEarlierResults; index++)
        {
            fixture.Visible = window.Items.First().Id;
            await window.LoadPreviousAsync();
            Assert.InRange(window.Items.Count, 1, 300);
        }
        Assert.False(window.HasEarlierResults);
        Assert.Equal(Fixture.BaseId + 1000, window.Items.First().Id);
        Assert.Contains(fixture.Requests, read => read.BeforeId > int.MaxValue);
    }

    [Fact]
    public async Task LatestVisiblePinsRejectHeldPublicationWithoutLosingRowsOrCount()
    {
        var fixture = new Fixture();
        var window = fixture.Window();
        await Fill(window);
        fixture.Visible = window.Items.Last().Id;
        fixture.Hold = new Hold();
        var pending = window.LoadMoreAsync();
        await fixture.Hold.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        fixture.Pins.Add(window.Items.First().Id);
        fixture.Hold.Release.TrySetResult();
        await pending;
        Assert.Equal(300, window.Items.Count);
        Assert.Equal(Fixture.BaseId + 1000, window.Items.First().Id);
        Assert.Equal(1000, window.TotalCount);
        Assert.True(window.HasError);
    }

    [Fact]
    public async Task PinnedHeadPreventsUnsafeForwardDispatch()
    {
        var fixture = new Fixture();
        var window = fixture.Window();
        await Fill(window);
        fixture.Pins.Add(window.Items.First().Id);
        var reads = fixture.Requests.Count;
        await window.LoadMoreAsync();
        Assert.Equal(reads, fixture.Requests.Count);
        Assert.Equal(300, window.Items.Count);
    }

    [Fact]
    public async Task ChangedSeekRebasesOnlyOnceWithinSixPageRefillBound()
    {
        var fixture = new Fixture();
        var window = fixture.Window();
        await Fill(window);
        fixture.Visible = window.Items.Last().Id;
        fixture.Version = "v2";
        var reads = fixture.Requests.Count;
        await window.LoadMoreAsync();
        Assert.Equal("v2", window.CollectionVersion);
        Assert.InRange(fixture.Requests.Count - reads, 2, 7);
        Assert.Contains(window.Items, row => row.Id == fixture.Visible);
    }

    [Fact]
    public async Task MissingDeepAnchorUsesVisibleNeighborAndIndependentAuthorityProof()
    {
        var fixture = new Fixture();
        var window = fixture.Window();
        await Fill(window);
        fixture.Visible = window.Items[250].Id;
        fixture.Pins.Add(window.Items[251].Id);
        for (var index = 0; index < 2; index++)
        {
            fixture.Visible = window.Items.Last().Id;
            await window.LoadMoreAsync();
        }
        var missing = window.Items.First().Id;
        fixture.Visible = window.Items[100].Id;
        fixture.Pins.Clear();
        fixture.Pins.Add(window.Items[101].Id);
        fixture.Ids.Remove(missing);
        await window.RefreshAsync();
        Assert.False(window.HasError);
        Assert.Equal(2, fixture.Proofs);
        Assert.Contains(window.Items, row => row.Id == fixture.Visible);
        Assert.DoesNotContain(window.Items, row => row.Id == missing);
        Assert.Equal(999, window.TotalCount);
    }

    [Fact]
    public async Task FailedMissingAnchorProofRetiresProtectedRowsAndCounts()
    {
        var fixture = new Fixture();
        var window = fixture.Window();
        await Fill(window);
        fixture.Visible = window.Items.Last().Id;
        await window.LoadMoreAsync();
        fixture.Ids.Remove(window.Items.First().Id);
        fixture.ProofError = new KanbanApiException(HttpStatusCode.ServiceUnavailable, "Unavailable");
        await window.RefreshAsync();
        Assert.True(window.IsAccessDenied);
        Assert.Empty(window.Items);
        Assert.Null(window.TotalCount);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task DenialStaysLatchedUntilCoherentAcceptedRetry(HttpStatusCode transient)
    {
        var fixture = new Fixture();
        var window = fixture.Window();
        fixture.Error = new KanbanApiException(HttpStatusCode.Forbidden, "Denied");
        await window.LoadMoreAsync();
        fixture.Error = new KanbanApiException(transient, "Unavailable");
        await window.RefreshAsync();
        Assert.True(window.IsAccessDenied);
        Assert.Null(window.TotalCount);
        fixture.Now = fixture.Now.AddMinutes(2);
        fixture.Error = null;
        await window.RefreshAsync();
        Assert.False(window.IsAccessDenied);
        Assert.Equal(50, window.Items.Count);
    }

    [Fact]
    public async Task ThrottleRetainsRowsAndDoesNotDispatchUntilExplicitCooldownExpires()
    {
        var fixture = new Fixture();
        var window = fixture.Window();
        await window.LoadMoreAsync();
        fixture.Error = new KanbanApiException(HttpStatusCode.TooManyRequests, "Wait");
        await window.LoadMoreAsync();
        var reads = fixture.Requests.Count;
        await window.RefreshAsync();
        Assert.Equal(reads, fixture.Requests.Count);
        Assert.Equal(50, window.Items.Count);
        Assert.Equal(1000, window.TotalCount);
    }

    [Fact]
    public async Task ReceiptDeletionInvalidatesHeldReadAndDuplicateReceiptDoesNotGuessCount()
    {
        var fixture = new Fixture();
        var window = fixture.Window();
        await window.LoadMoreAsync();
        fixture.Hold = new Hold();
        var pending = window.RefreshAsync();
        await fixture.Hold.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var deleted = window.Items[0].Id;
        window.AcknowledgeDeletion(deleted);
        window.AcknowledgeDeletion(deleted);
        window.AcknowledgeDeletion(1);
        fixture.Hold.Release.TrySetResult();
        await pending;
        Assert.Equal(999, window.TotalCount);
        Assert.DoesNotContain(window.Items, row => row.Id == deleted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplacedSameOwnerWindowCannotAcceptHeldSuccessOrDenial(bool denial)
    {
        var original = new Fixture();
        var fresh = new Fixture { Version = "fresh" };
        var window = original.Window();
        await window.LoadMoreAsync();
        original.Hold = new Hold();
        original.Error = denial ? new KanbanApiException(HttpStatusCode.Forbidden, "Denied") : null;
        var pending = window.RefreshAsync();
        await original.Hold.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        fresh.Bind(window);
        await window.LoadMoreAsync();
        original.Hold.Release.TrySetResult();
        await pending;
        Assert.Equal("fresh", window.CollectionVersion);
        Assert.False(window.IsAccessDenied);
        Assert.Equal(50, window.Items.Count);
    }

    [Fact]
    public async Task CompleteLocalHistoryRemainsCompleteWithoutHostedWindowTruncation()
    {
        var rows = Enumerable.Range(1, 1000).Select(id => new AiConversationSummaryDto { Id = id }).ToArray();
        var window = new AiHistoryWindowCollection<AiConversationSummaryDto>(row => row.Id);
        window.Reset((_, _) => Task.FromResult(new PageDto<AiConversationSummaryDto>(rows, null, "local", 1000)),
            () => true, () => new(null, new HashSet<long>()), completeLocal: true);
        await window.LoadMoreAsync();
        Assert.Equal(1000, window.Items.Count);
        Assert.True(window.IsComplete);
    }

    private static async Task Fill(AiHistoryWindowCollection<AiConversationSummaryDto> window)
    {
        for (var index = 0; index < 6; index++) await window.LoadMoreAsync();
        Assert.Equal(300, window.Items.Count);
    }

    private sealed class Hold
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Fixture
    {
        public const long BaseId = 5_000_000_000;
        public List<long> Ids { get; } = Enumerable.Range(1, 1000).Select(index => BaseId + index).Reverse().ToList();
        public List<AiHistoryWindowRead> Requests { get; } = [];
        public HashSet<long> Pins { get; } = [];
        public long? Visible { get; set; }
        public string Version { get; set; } = "v1";
        public Hold? Hold { get; set; }
        public Exception? Error { get; set; }
        public Exception? ProofError { get; set; }
        public PageDto<AiConversationSummaryDto>? OverridePage { get; set; }
        public int Proofs { get; private set; }
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public AiHistoryWindowCollection<AiConversationSummaryDto> Window()
        {
            var window = new AiHistoryWindowCollection<AiConversationSummaryDto>(row => row.Id, () => Now);
            Bind(window);
            return window;
        }
        public void Bind(AiHistoryWindowCollection<AiConversationSummaryDto> window) => window.Reset(Read,
            () => true, () => new(Visible, Pins), _ =>
            {
                Proofs++;
                return ProofError is null ? Task.CompletedTask : Task.FromException(ProofError);
            });
        private async Task<PageDto<AiConversationSummaryDto>> Read(AiHistoryWindowRead read, CancellationToken token)
        {
            Requests.Add(read);
            var error = Error;
            var page = OverridePage ?? Page(read);
            if (Hold is { } hold)
            {
                hold.Entered.TrySetResult();
                await hold.Release.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            if (error is not null) throw error;
            return page;
        }
        private PageDto<AiConversationSummaryDto> Page(AiHistoryWindowRead read)
        {
            var anchor = read.AnchorId ?? read.BeforeId;
            var index = anchor is { } id ? Ids.IndexOf(id) : 0;
            if (index < 0) throw new KanbanApiException(HttpStatusCode.NotFound, "Missing", "paging_resource_not_found");
            var start = read.Cursor is { } cursor ? int.Parse(cursor) : read.BeforeId.HasValue ? Math.Max(0, index - 50) : index;
            var end = read.BeforeId.HasValue ? index : Ids.Count;
            var rows = Ids.Skip(start).Take(Math.Min(50, end - start)).Select(id => new AiConversationSummaryDto { Id = id }).ToArray();
            var next = read.BeforeId.HasValue ? start > 0 ? Math.Max(0, start - 50).ToString() : null
                : start + rows.Length < Ids.Count ? (start + rows.Length).ToString() : null;
            return new(rows, next, Version, read.Cursor is null ? Ids.Count : null,
                IsAnchoredWindow: anchor.HasValue);
        }
    }
}
