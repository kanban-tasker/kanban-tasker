using System;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.WinUI.Helpers;
using Microsoft.UI.Xaml;

namespace KanbanTasker.WinUI.Views;

public sealed partial class BoardView
{
    private ReversibleListViewport? _stepViewport;
    private ReversibleListViewport? _attachmentViewport;

    private ReversibleListViewport StepViewport => _stepViewport ??= new(StepRows,
        item => (item as TaskStepDto)?.Id, () => ViewModel?.VisibleStepId,
        id => ViewModel?.CaptureStepAnchor(id),
        () => ViewModel is { } model && model.OwnsStepWindow(model.CurrentTask.ID));

    private ReversibleListViewport AttachmentViewport => _attachmentViewport ??= new(AttachmentRows,
        item => (item as AttachmentListItemViewModel)?.Attachment?.Id,
        () => ViewModel?.VisibleAttachmentId, id => ViewModel?.CaptureAttachmentAnchor(id),
        () => ViewModel is { } model && model.OwnsAttachmentWindow(model.CurrentTask.ID));

    private void StepRows_Loaded(object sender, RoutedEventArgs args) => StepViewport.Loaded();

    private void StepRows_Unloaded(object sender, RoutedEventArgs args) => _stepViewport?.Unloaded();

    private void AttachmentRows_Loaded(object sender, RoutedEventArgs args) => AttachmentViewport.Loaded();

    private void AttachmentRows_Unloaded(object sender, RoutedEventArgs args) => _attachmentViewport?.Unloaded();

    private void AttachmentWindowChanged(object? sender, EventArgs args)
    {
        if (sender is not BoardViewModel model || !ReferenceEquals(model, ViewModel))
            return;

        var task = model.CurrentTask;
        AttachmentViewport.WindowChanged(() => ReferenceEquals(model, ViewModel)
            && ReferenceEquals(task, model.CurrentTask) && model.OwnsAttachmentWindow(task.ID),
            startAtFirstRow: model.VisibleAttachmentId is null);
    }

    private void StepWindowChanged(object? sender, EventArgs args)
    {
        if (sender is not BoardViewModel model || !ReferenceEquals(model, ViewModel))
            return;

        var task = model.CurrentTask;
        StepViewport.WindowChanged(() => ReferenceEquals(model, ViewModel)
            && ReferenceEquals(task, model.CurrentTask) && model.OwnsStepWindow(task.ID),
            startAtFirstRow: model.VisibleStepId is null);
    }
}
