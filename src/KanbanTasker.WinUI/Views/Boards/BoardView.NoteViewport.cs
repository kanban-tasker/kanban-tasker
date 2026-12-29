using System;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.WinUI.Helpers;
using Microsoft.UI.Xaml;

namespace KanbanTasker.WinUI.Views;

public sealed partial class BoardView
{
    private ReversibleListViewport? _noteViewport;

    private ReversibleListViewport NoteViewport => _noteViewport ??= new(NoteRows,
        item => (item as TaskNoteVersionDto)?.Id, () => ViewModel?.VisibleNoteId,
        id => ViewModel?.CaptureNoteAnchor(id),
        () => ViewModel is { } model && model.OwnsNoteWindow(model.CurrentTask.ID));

    private void NoteRows_Loaded(object sender, RoutedEventArgs args) => NoteViewport.Loaded();

    private void NoteRows_Unloaded(object sender, RoutedEventArgs args) => _noteViewport?.Unloaded();

    private void NoteWindowChanged(object? sender, EventArgs args)
    {
        if (sender is not BoardViewModel model || !ReferenceEquals(model, ViewModel))
            return;

        var task = model.CurrentTask;
        NoteViewport.WindowChanged(() => ReferenceEquals(model, ViewModel)
            && ReferenceEquals(task, model.CurrentTask) && model.OwnsNoteWindow(task.ID));
    }
}
