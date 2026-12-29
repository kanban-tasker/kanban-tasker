using KanbanTasker.Presentation.Models.KanbanBoard;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class KanbanBoardColumnFocusTests
{
    [Fact]
    public void KeyboardFocusChangesNotifyTheColumnReadAdmissionObserver()
    {
        var column = new KanbanBoardColumn();
        var changes = new List<string?>();
        column.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        column.IsKeyboardFocusPinned = true;

        Assert.True(column.IsInteractionPinned);
        Assert.Contains(nameof(KanbanBoardColumn.IsKeyboardFocusPinned), changes);
        Assert.Contains(nameof(KanbanBoardColumn.IsInteractionPinned), changes);
    }

    [Fact]
    public void RepeatedFocusStateDoesNotScheduleAdditionalColumnReads()
    {
        var column = new KanbanBoardColumn();
        var notifications = 0;
        column.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(KanbanBoardColumn.IsKeyboardFocusPinned))
            {
                notifications++;
            }
        };

        column.IsKeyboardFocusPinned = true;
        column.IsKeyboardFocusPinned = true;
        column.IsKeyboardFocusPinned = false;
        column.IsKeyboardFocusPinned = false;

        Assert.False(column.IsInteractionPinned);
        Assert.Equal(2, notifications);
    }
}
