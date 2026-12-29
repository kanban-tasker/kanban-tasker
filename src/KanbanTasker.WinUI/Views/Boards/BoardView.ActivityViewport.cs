using System;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.WinUI.Helpers;
using Microsoft.UI.Xaml;

namespace KanbanTasker.WinUI.Views;

public sealed partial class BoardView
{
    private ReversibleListViewport? _activityViewport;

    private ReversibleListViewport ActivityViewport => _activityViewport ??= new(ActivityRows,
        item => (item as TaskActivityEntryDto)?.Id, () => ViewModel?.VisibleActivityId,
        id => ViewModel?.CaptureActivityAnchor(id),
        () => ViewModel is { } model && model.OwnsActivityWindow(model.CurrentTask.ID));

    private void ActivityRows_Loaded(object sender, RoutedEventArgs args) => ActivityViewport.Loaded();

    private void ActivityRows_Unloaded(object sender, RoutedEventArgs args) => _activityViewport?.Unloaded();

    private void ActivityWindowChanged(object? sender, EventArgs args)
    {
        if (sender is not BoardViewModel model || !ReferenceEquals(model, ViewModel))
            return;

        var task = model.CurrentTask;
        ActivityViewport.WindowChanged(() => ReferenceEquals(model, ViewModel)
            && ReferenceEquals(task, model.CurrentTask) && model.OwnsActivityWindow(task.ID));
    }
}
