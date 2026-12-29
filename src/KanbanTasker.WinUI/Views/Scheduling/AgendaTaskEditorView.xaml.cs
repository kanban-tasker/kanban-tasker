using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.Linq;

namespace KanbanTasker.WinUI.Views;

public sealed partial class AgendaTaskEditorView : UserControl
{
    public AgendaTaskEditorView()
    {
        InitializeComponent();
    }

    private void RemoveTagButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is AgendaTaskEditorViewModel viewModel &&
            sender is FrameworkElement { DataContext: KanbanTasker.Presentation.Models.KanbanTagChip tag })
            viewModel.RemoveTaskTag(tag.Name);
    }

    private async void EditTagsButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not AgendaTaskEditorViewModel viewModel)
        {
            return;
        }

        if (viewModel.WorkspaceId is not > 0)
        {
            return;
        }

        var editorTask = viewModel.CurrentTask;
        var dialog = new TaskTagPickerDialog(
            App.Current.ServiceHost.Services.GetRequiredService<IWorkspaceTagCatalogService>(),
            App.Current.ServiceHost.Services.GetRequiredService<IWorkspaceTagCatalogChangedNotifier>(),
            viewModel.WorkspaceId.Value,
            SplitTags(viewModel.CurrentTask.Tags))
        {
            XamlRoot = XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (!ReferenceEquals(editorTask, viewModel.CurrentTask)) return;
        foreach (var name in dialog.DeletedNames) viewModel.RemoveTaskTag(name);
        if (result == ContentDialogResult.Primary)
        {
            viewModel.TryApplyTagSelection(editorTask, dialog.SelectedTags);
        }
    }

    private static IEnumerable<string> SplitTags(string? tags) =>
        (tags ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Distinct(StringComparer.OrdinalIgnoreCase);
}
