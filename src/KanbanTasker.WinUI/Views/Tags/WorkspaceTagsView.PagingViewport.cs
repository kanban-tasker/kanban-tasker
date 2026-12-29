using System;
using KanbanTasker.Shared.Dto;
using KanbanTasker.WinUI.Helpers;
using Microsoft.UI.Xaml;

namespace KanbanTasker.WinUI.Views;

public sealed partial class WorkspaceTagsView
{
    private ReversibleListViewport? _tagViewport;
    private ReversibleListViewport TagViewport => _tagViewport ??= new(WorkspaceTagsList,
        row => (row as TaskTagDto)?.Id, () => ViewModel.VisibleTagId,
        ViewModel.CaptureTagAnchor, () => ViewModel.OwnsTagWindow(ViewModel.TagWindowGeneration));

    private void WorkspaceTagsList_Loaded(object sender, RoutedEventArgs args)
    {
        ViewModel.TagWindowChanged -= TagWindowChanged;
        ViewModel.TagWindowChanged += TagWindowChanged;
        TagViewport.Loaded();
    }

    private void WorkspaceTagsList_Unloaded(object sender, RoutedEventArgs args)
    {
        ViewModel.TagWindowChanged -= TagWindowChanged;
        _tagViewport?.Unloaded();
    }

    private void TagWindowChanged(object? sender, EventArgs args)
    {
        var generation = ViewModel.TagWindowGeneration;
        TagViewport.WindowChanged(() => ViewModel.OwnsTagWindow(generation));
    }
}
