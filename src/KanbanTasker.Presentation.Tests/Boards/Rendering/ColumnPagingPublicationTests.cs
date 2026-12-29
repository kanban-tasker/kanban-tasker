using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Models.KanbanBoard;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class ColumnPagingPublicationTests
{
    [Fact]
    public void ViewDefersPagingReadyWakeAndRejectsRecycledColumn()
    {
        using var stream = typeof(ColumnPagingPublicationTests).Assembly
            .GetManifestResourceStream("WinUi.KanbanColumnViewport.Source");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        var source = reader.ReadToEnd();
        var start = source.IndexOf("if (args.PropertyName == nameof(KanbanBoardColumn.LoadMoreCommand))", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("if (args.PropertyName == nameof(KanbanBoardColumn.IsTaskWindowCurrent))", start, StringComparison.Ordinal);
        var wake = source[start..end];
        Assert.Contains("DispatcherQueue.TryEnqueue", wake);
        Assert.Contains("ReferenceEquals(Column, observedColumn)", wake);
        Assert.Contains("LoadInitialPage()", wake);
    }

    [Fact]
    public async Task LateReadmissionBeforeReadyPublicationDoesNotReenterOrRefetchExhaustedEmptyColumn()
    {
        var column = new KanbanBoardColumn { UsesBoundedHeaderWindow = true };
        var queued = new Queue<Action>();
        var ready = false;
        var publishing = false;
        var reads = 0;
        var pendingRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        column.LoadMoreCommand = new AsyncRelayCommand(async () =>
        {
            Assert.False(publishing);
            reads++;
            await pendingRead.Task;
            ready = false;
            column.UpdatePaging(0, false, false, false, string.Empty);
        }, () => ready);
        column.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(KanbanBoardColumn.LoadMoreCommand))
                queued.Enqueue(ReadIfAdmitted);
        };

        // The prime pass sees no admission; readmission arrives before command readiness.
        column.SetTaskReadAdmission(false);
        column.SetTaskReadAdmission(true);
        ReadIfAdmitted();
        Assert.Equal(0, reads);

        ready = true;
        publishing = true;
        column.UpdatePaging(1, false, true, false, string.Empty);
        column.UpdatePaging(1, false, true, false, string.Empty);
        Assert.Equal(0, reads);
        publishing = false;
        while (queued.TryDequeue(out var callback)) callback();
        Assert.Equal(1, reads);

        pendingRead.SetResult();
        await column.LoadMoreCommand.ExecutionTask!.WaitAsync(TimeSpan.FromSeconds(5));
        while (queued.TryDequeue(out var callback)) callback();
        Assert.Equal(1, reads);
        Assert.Empty(column.Cards);

        void ReadIfAdmitted()
        {
            if (column.IsTaskReadAdmitted && column.Cards.Count == 0
                && column.LoadMoreCommand.CanExecute(null))
                column.LoadMoreCommand.Execute(null);
        }
    }
}
