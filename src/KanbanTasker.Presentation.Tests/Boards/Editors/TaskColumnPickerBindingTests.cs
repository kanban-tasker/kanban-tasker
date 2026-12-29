using System.Xml.Linq;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class TaskColumnPickerBindingTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void TaskColumnBrowsingUsesBoundedForwardAndBackwardIntentInsideThePicker()
    {
        var markup = ReadMarkup();
        var rows = Assert.Single(markup.Descendants(), element => (string?)element.Attribute(Xaml + "Name") == "TaskColumnChoices");
        Assert.Contains(rows.Ancestors(), element => element.Name.LocalName == "Flyout");
        Assert.Equal("Name", (string?)rows.Attribute("DisplayMemberPath"));
        Assert.Null(rows.Attribute("ItemsSource"));
        Assert.Equal("None", (string?)rows.Attribute("SelectionMode"));
        Assert.Null(rows.Attribute("SelectedItem"));
        Assert.Equal("TaskColumnChoices_ItemClick", (string?)rows.Attribute("ItemClick"));
        Assert.DoesNotContain(markup.Descendants(), element => (string?)element.Attribute("Content") == "Load more column choices");
        using var stream = typeof(TaskColumnPickerBindingTests).Assembly.GetManifestResourceStream("WinUi.TaskColumnPicker.Source");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        var source = reader.ReadToEnd();
        Assert.Contains("TaskColumnChoices.ItemsSource = picker.Window.Items", source);
        Assert.Contains("picker.LoadMoreAsync()", source);
        Assert.Contains("picker.LoadPreviousAsync()", source);
        Assert.Contains("IncrementalScroll.SetCommand(TaskColumnChoices, _taskColumnMore)", source);
        Assert.Contains("IncrementalScroll.SetPreviousCommand(TaskColumnChoices, _taskColumnPrevious)", source);
        Assert.Contains("picker.CaptureViewport", source);
        Assert.Contains("picker.Dispose()", source);
        Assert.DoesNotContain("LoadMoreBoardColumnsCommand", source);
        var local = Assert.Single(markup.Descendants(), element => (string?)element.Attribute(Xaml + "Name") == "LocalTaskColumn");
        Assert.Equal("{Binding CurrentTask.Category, Mode=TwoWay}", (string?)local.Attribute("SelectedItem"));
        Assert.Equal("{x:Bind ViewModel.UsesTaskPages, Mode=OneWay, Converter={StaticResource InvertBooleanConverter}}",
            (string?)local.Attribute(Xaml + "Load"));
        Assert.Equal("{x:Bind GetLocalTaskColumnOwner(ViewModel, ViewModel.UsesTaskPages), Mode=OneWay}",
            (string?)local.Attribute("DataContext"));
        Assert.Contains("return usesTaskPages ? null : owner;", source);
        Assert.Null(local.Attribute("SelectionChanged"));
        Assert.DoesNotContain("LocalTaskColumn_SelectionChanged", source);
        Assert.DoesNotContain("owner.CurrentTask.Category = name", source);
        var close = Assert.Single(markup.Descendants(), element => (string?)element.Attribute("Command") == "{Binding CancelEditCommand, Mode=OneWay}");
        Assert.Equal("Close", (string?)close.Attribute("ToolTipService.ToolTip"));
        // Empty-list focus can remain on the presenter. Restore only the unchanged opening focus,
        // not exclusively ListView focus, and never override a user move during the awaited read.
        Assert.Contains("FocusCurrentTaskColumn(picker, initialFocus)", source);
        Assert.Contains("ReferenceEquals(FocusManager.GetFocusedElement(TaskColumnChoices.XamlRoot), initialFocus)", source);
        Assert.Contains("picker.Window.Items.FirstOrDefault(row => row.Id == picker.SelectedColumn?.Id)", source);
        Assert.DoesNotContain("picker.Window.Items.Contains(current)", source);
    }

    [Fact]
    public void CompleteSmallBoardsHaveNoPagingChromeAndFailuresHaveNamedRecovery()
    {
        var flyout = Assert.Single(ReadMarkup().Descendants(), element => (string?)element.Attribute(Xaml + "Name") == "TaskColumnFlyout");
        var retry = Assert.Single(flyout.Descendants(), element => element.Name.LocalName == "Button");
        Assert.Equal("Retry loading columns", (string?)retry.Attribute("Content"));
        Assert.Equal("TaskColumnRetry_Click", (string?)retry.Attribute("Click"));
        Assert.Equal("Collapsed", (string?)retry.Parent!.Attribute("Visibility"));
        var loading = Assert.Single(flyout.Descendants(), element => (string?)element.Attribute("Text") == "Loading columns…");
        Assert.Equal("Collapsed", (string?)loading.Attribute("Visibility"));
        Assert.Equal("Polite", (string?)loading.Attribute("AutomationProperties.LiveSetting"));
        var rows = Assert.Single(flyout.Descendants(), element => element.Name.LocalName == "ListView");
        Assert.Equal("Column choices", (string?)rows.Attribute("AutomationProperties.Name"));
        Assert.Null(rows.Attribute("Height"));
        var trigger = Assert.Single(flyout.Ancestors(), element => element.Name.LocalName == "Button");
        Assert.Equal("{Binding CurrentTask.Category}", (string?)trigger.Attribute("AutomationProperties.Name"));
        Assert.Equal("{Binding ElementName=TaskColumnLabel}", (string?)trigger.Attribute("AutomationProperties.LabeledBy"));
    }

    [Fact]
    public void ChangedPickerStatusRaisesAnOwnedListenerGuardedLiveRegionEvent()
    {
        using var stream = typeof(TaskColumnPickerBindingTests).Assembly.GetManifestResourceStream("WinUi.TaskColumnPicker.Source");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        var source = System.Text.RegularExpressions.Regex.Replace(reader.ReadToEnd(), @"\s+", " ");

        Assert.Contains("ReferenceEquals(sender, _taskColumnPicker)", source);
        Assert.Contains("var loadingStarted = isLoading && !_taskColumnWasLoading;", source);
        Assert.Contains("var errorChanged = error.Length > 0 && error != _taskColumnLastError;", source);
        Assert.Contains("_taskColumnWasLoading = isLoading;", source);
        Assert.Contains("_taskColumnLastError = error;", source);
        Assert.Contains("if (loadingStarted) AnnounceTaskColumnStatus(picker, TaskColumnLoading);", source);
        Assert.Contains("if (errorChanged) AnnounceTaskColumnStatus(picker, TaskColumnError);", source);
        Assert.True(source.IndexOf("TaskColumnErrorPanel.Visibility =", StringComparison.Ordinal)
            < source.IndexOf("if (errorChanged) AnnounceTaskColumnStatus", StringComparison.Ordinal));
        Assert.Contains("!ReferenceEquals(_taskColumnPicker, picker) || !OwnsTaskColumnPicker()", source);
        Assert.Contains("!status.IsLoaded || status.XamlRoot is null", source);
        Assert.Contains("!AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged)", source);
        Assert.Contains("FrameworkElementAutomationPeer.FromElement(status)", source);
        Assert.Contains("FrameworkElementAutomationPeer.CreatePeerForElement(status)", source);
        Assert.Contains("peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);", source);
        Assert.Contains("_taskColumnWasLoading = false;", source);
        Assert.Contains("_taskColumnLastError = string.Empty;", source);
    }

    private static XDocument ReadMarkup()
    {
        using var stream = typeof(TaskColumnPickerBindingTests).Assembly.GetManifestResourceStream("WinUi.BoardView.Xaml");
        Assert.NotNull(stream);
        return XDocument.Load(stream);
    }
}
