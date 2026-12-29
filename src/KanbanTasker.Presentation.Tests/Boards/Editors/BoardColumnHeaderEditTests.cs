using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class BoardColumnHeaderEditTests
{
    [Fact]
    public void HeaderHasAnAccessibleEditActionExceptForUnassignedColumns()
    {
        var markup = Read("WinUi.KanbanColumnControl.Xaml");

        Assert.Contains("Click=\"EditColumnButton_Click\"", markup);
        Assert.Contains("AutomationProperties.Name=\"Edit column\"", markup);
        Assert.Contains("ToolTipService.ToolTip=\"Edit column\"", markup);
        Assert.Contains("Column.IsReadOnlyUnassigned", markup);

        var control = Read("WinUi.KanbanColumnControl.Source");

        Assert.Contains("IsReadOnlyUnassigned: false, Id: > 0", control);
        Assert.Contains("new KanbanEditColumnRequestedEventArgs(column.Id, column.Name)", control);
    }

    [Fact]
    public void HeaderEditIsForwardedOnceThroughTheExistingBoardEditor()
    {
        var board = Read("WinUi.KanbanBoardControl.Source");
        var view = Read("WinUi.BoardView.Source");

        Assert.Contains("columnControl.EditColumnRequested -= ColumnControl_EditColumnRequested;", board);
        Assert.Contains("columnControl.EditColumnRequested += ColumnControl_EditColumnRequested;", board);
        Assert.Contains("EditColumnRequested?.Invoke(this, e);", board);
        Assert.Contains("customKanbanBoard.EditColumnRequested += CustomKanbanBoard_EditColumnRequested;", view);
        Assert.Contains("customKanbanBoard.EditColumnRequested -= CustomKanbanBoard_EditColumnRequested;", view);
        Assert.Contains("await ShowColumnEditorAsync(e.ColumnId, e.ColumnName);", view);
        Assert.Contains("ShowPagedColumnEditAsync(delete: false, columnId: columnId)", view);
    }

    [Fact]
    public void LocalHeaderSelectsItsExactColumnAndCannotSaveIntoANewBoardOwner()
    {
        var view = Read("WinUi.BoardView.Source");
        var start = view.IndexOf("private async Task ShowLocalColumnEditAsync", StringComparison.Ordinal);
        var end = view.IndexOf("private async void DeleteColumnMenuItem_Click", start, StringComparison.Ordinal);
        var editor = view[start..end];

        Assert.Contains("var owner = ViewModel;", editor);
        Assert.Contains("owner.Columns.FirstOrDefault(column => column.Id == columnId)", editor);
        Assert.Contains("columnPicker.SelectedItem = target.ColumnName;", editor);
        Assert.Contains("ReferenceEquals(owner, ViewModel) && IsLoaded", editor);
        Assert.Contains("owner.UpdateColumnDetails(", editor);
        Assert.Contains("if (_isColumnEditorOpen || !IsLoaded)", view);
        Assert.Contains("_isColumnEditorOpen = false;", view);
    }

    private static string Read(string name)
    {
        using var stream = typeof(BoardColumnHeaderEditTests).Assembly.GetManifestResourceStream(name);
        Assert.NotNull(stream);

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
