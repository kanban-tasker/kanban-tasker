using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class BoardColumnDialogBindingTests
{
    [Fact]
    public void ColumnOrderDialogUsesVirtualizedReversibleScrollAndOnlyShowsMoveActions()
    {
        var source = Read("WinUi.BoardColumnDialogs.Source");
        var start = source.IndexOf("private async Task ShowPagedColumnOrderAsync", StringComparison.Ordinal);
        var end = source.IndexOf("private async Task ShowPagedColumnEditAsync", start, StringComparison.Ordinal);
        var order = source[start..end];
        Assert.Contains("ItemsSource = editor.Columns", order);
        Assert.Contains("MaxHeight = 360", order);
        Assert.Contains("IncrementalScroll.SetCommand(list, more)", order);
        Assert.Contains("IncrementalScroll.SetPreviousCommand(list, previous)", order);
        Assert.Contains("BrowseAsync(editor.LoadMoreAsync)", order);
        Assert.Contains("BrowseAsync(editor.LoadPreviousAsync)", order);
        Assert.Contains("ReversibleListViewport", order);
        Assert.Contains("editor.CaptureViewport", order);
        Assert.Contains("viewport.WindowChanged(IsCurrent)", order);
        Assert.Contains("ReferenceEquals(owner, ViewModel)", order);
        Assert.Contains("list.SelectedItem = editor.SelectedColumn;", order);
        Assert.Contains("Close and reopen Manage columns to try again.", order);
        Assert.Contains("IncrementalScroll.SetHasError", order);
        Assert.Contains("Content = \"Move up\"", order);
        Assert.Contains("Content = \"Move down\"", order);
        Assert.Contains("owner.SaveColumnOrderAsync(editor)", order);
        Assert.Contains("viewport.Unloaded()", order);
        Assert.Contains("IncrementalScroll.SetCommand(list, null)", order);
        Assert.DoesNotContain("editor.Summary", order);
        Assert.DoesNotContain("RetryAsync", order);
        foreach (var label in new[] { "Next", "Earlier", "Beginning", "Retry" })
            Assert.DoesNotContain($"Content = \"{label}\"", order);
    }

    [Fact]
    public void ColumnOpenFailuresDoNotExposeInternalExceptionMessages()
    {
        var source = Read("WinUi.BoardColumnDialogs.Source");
        var handler = source[..source.IndexOf("private async Task ShowPagedColumnOrderAsync", StringComparison.Ordinal)];
        Assert.DoesNotContain("Content = exception.Message", handler);
        Assert.Contains("Category={exception.GetType().Name}", handler);
        Assert.Contains("!ReferenceEquals(owner, ViewModel) || !IsLoaded", handler);
        Assert.Contains("Please try opening Columns again.", handler);
    }

    [Fact]
    public void AddColumnAwaitsOutcomeAndPreventsOverlappingWrites()
    {
        var source = Read("WinUi.BoardView.Source");
        var start = source.IndexOf("private async void AddColumnMenuItem_Click", StringComparison.Ordinal);
        var end = source.IndexOf("private async void EditBoardDetailsButton_Click", start, StringComparison.Ordinal);
        var handler = source[start..end];
        Assert.Contains("if (_isAddingColumn) return;", handler);
        Assert.Contains("var saved = await owner.CreatePagedColumnAsync();", handler);
        Assert.Contains("saved || !ReferenceEquals(owner, ViewModel) || !IsLoaded", handler);
        Assert.Contains("Title = \"Column could not be added\"", handler);
        Assert.Contains("finally", handler);
        Assert.Contains("_isAddingColumn = false;", handler);
    }

    [Fact]
    public void ColumnEditorScrollsAutomaticallyAndPreservesDraftWhileBrowsing()
    {
        var source = Read("WinUi.BoardColumnDialogs.Source");
        Assert.Contains("editor.CanSave && editor.HasChanges", source);
        Assert.Contains("editor.CanSave && editor.SelectedColumn is not null", source);
        Assert.Contains("if (editor.SelectedColumn is not { } selected)", source);
        var edit = source[source.IndexOf("private async Task ShowPagedColumnEditAsync", StringComparison.Ordinal)..];
        Assert.Contains("await editor.LoadAroundAsync(columnId);", edit);
        Assert.Contains("column.Id == requested", edit);
        Assert.Contains("using var picker = new ColumnEditPicker(editor);", edit);
        Assert.Contains("picker.ReadColumnsAsync = BrowseAsync;", edit);
        Assert.DoesNotContain("editor.Summary", edit);
        foreach (var label in new[] { "Next", "Earlier", "Beginning", "Retry" })
            Assert.DoesNotContain($"Content = \"{label}\"", edit);

        var selection = source[source.IndexOf("void Select()", StringComparison.Ordinal)..];
        var draftGuard = selection.IndexOf("if (draftColumnId == column.Id)", StringComparison.Ordinal);
        Assert.InRange(selection.IndexOf("if (busy)", StringComparison.Ordinal), 0, draftGuard);
        Assert.True(draftGuard < selection.IndexOf("name.Text = column.Name;", StringComparison.Ordinal));
        var browse = selection[selection.IndexOf("async Task BrowseAsync", StringComparison.Ordinal)..selection.IndexOf("dialog.Closed", StringComparison.Ordinal)];
        Assert.DoesNotContain("name.Text =", browse);
        Assert.DoesNotContain("SelectColumn", browse);
    }

    [Fact]
    public void DropdownUsesNormalVirtualizedScrollWithBackwardReadsAndExplicitErrorRecovery()
    {
        var source = Read("WinUi.ColumnEditPicker.Source");
        Assert.Contains("ItemsSource = editor.Pages.Items", source);
        Assert.Contains("IncrementalScroll.SetCommand(_rows, _more)", source);
        Assert.Contains("IncrementalScroll.SetPreviousCommand(_rows, _previous)", source);
        Assert.Contains("ReversibleListViewport", source);
        Assert.Contains("editor.CaptureViewport", source);
        Assert.Contains("if (_editor.Pages.HasError)", source);
        Assert.Contains("await BrowseAsync(_editor.RetryAsync);", source);
        Assert.Contains("_editor.SelectColumn(row)", source);
        Assert.Contains("VirtualKey.Enter or VirtualKey.Space", source);
        Assert.Contains("_rows.SelectedItem is not BoardColumnSummaryDto row", source);
        Assert.Contains("_viewport.Unloaded();", source);
    }

    [Fact]
    public void ActualDestinationDialogKeepsIndependentSelectionAndExposesBackwardReads()
    {
        var source = Read("WinUi.BoardDestinationDialog.Source");
        Assert.Contains("picker.LoadPreviousAsync()", source);
        Assert.Contains("picker.LoadBeginningAsync()", source);
        Assert.Contains("picker.TrySelect", source);
        Assert.Contains("picker.SelectedChoice", source);
        Assert.Contains("picker.CanSelect", source);
    }

    private static string Read(string name)
    {
        using var stream = typeof(BoardColumnDialogBindingTests).Assembly.GetManifestResourceStream(name);
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
