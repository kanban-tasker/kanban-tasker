using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Fact]
    public void SummaryCannotBeSavedAsACompleteBoard()
    {
        var summary = SummaryBoard();
        Assert.False(summary.HasCompleteDetails);
        Assert.Empty(summary.Notes);
        Assert.Throws<InvalidOperationException>(() => summary.ToBoardDTO());
    }

    [Fact]
    public async Task SummaryHydrationCoalescesReadsAndPreservesCompleteNotes()
    {
        var subject = SummaryModel();
        var pending = new TaskCompletionSource<BoardDto>();
        var reads = 0;
        subject.ConfigureSummaryDetails(_ => { reads++; return pending.Task; }, action => action());
        var first = subject.EnsureCompleteBoardAsync();
        var second = subject.EnsureCompleteBoardAsync();
        Assert.Equal(1, reads);
        pending.SetResult(new() { Id = 7, WorkspaceId = 11, Name = "Board", Notes = new string('n', 2000) });
        await Task.WhenAll(first, second);
        Assert.True(subject.Board.HasCompleteDetails);
        Assert.Equal(2000, subject.Board.ToBoardDTO().Notes.Length);
        await subject.EnsureCompleteBoardAsync();
        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task SummaryHydrationRejectsChangedOwnerAndAllowsSafeRetry()
    {
        var subject = SummaryModel();
        var current = false;
        subject.ConfigureSummaryDetails(_ => Task.FromResult(new BoardDto { Id = 7, WorkspaceId = 11 }),
            action => { if (!current) throw new OperationCanceledException(); action(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => subject.EnsureCompleteBoardAsync());
        Assert.False(subject.Board.HasCompleteDetails);
        current = true;
        await subject.EnsureCompleteBoardAsync();
        Assert.True(subject.Board.HasCompleteDetails);
    }

    [Fact]
    public async Task SummaryHydrationRejectsMismatchedEntity()
    {
        var subject = SummaryModel();
        subject.ConfigureSummaryDetails(_ => Task.FromResult(new BoardDto { Id = 8, WorkspaceId = 11 }), action => action());
        await Assert.ThrowsAsync<InvalidOperationException>(() => subject.EnsureCompleteBoardAsync());
        Assert.False(subject.Board.HasCompleteDetails);
    }

    private static PresentationBoard SummaryBoard() => new(new BoardSummaryDto(7, 11, "Board", "Truncated preview",
        DateTimeOffset.UtcNow, null, 10_000));

    private static BoardViewModel SummaryModel() => new(SummaryBoard(), CreateProxy<IBoardServices>(),
        CreateProxy<IBoardReadService>(), CreateProxy<ITaskServices>(), CreateProxy<ITagServices>());
}
