using System.Linq;
using CommunityToolkit.Mvvm.Input;
using KanbanTasker.WinUI.Helpers;
using Microsoft.UI.Xaml;

namespace KanbanTasker.WinUI.Views;

public sealed partial class TaskTagPickerDialog
{
    private ReversibleListViewport? _tagViewport;
    private IAsyncRelayCommand? _moreTagCommand;
    private IAsyncRelayCommand? _previousTagCommand;
    private ReversibleListViewport TagViewport => _tagViewport ??= new(TagsList,
        row => row is TaskTagPickerItem item && _tagPicker.Pages.Items.Any(tag => tag.Id == item.Tag.Id)
            ? item.Tag.Id : null,
        () => _tagPicker.VisibleTagId, _tagPicker.CaptureTagAnchor,
        () => !_isClosed && _tagSession is not null && _tagPicker.OwnsWindow(_tagPicker.WindowGeneration));

    private void TagsList_Loaded(object sender, RoutedEventArgs args)
    {
        _moreTagCommand ??= new AsyncRelayCommand(() => LoadPagedWindowAsync(false), () => _tagPicker.CanLoadMore);
        _previousTagCommand ??= new AsyncRelayCommand(() => LoadPagedWindowAsync(true), () => _tagPicker.CanLoadPrevious);
        IncrementalScroll.SetCommand(TagsList, _moreTagCommand);
        IncrementalScroll.SetPreviousCommand(TagsList, _previousTagCommand);
        _tagPicker.PropertyChanged -= TagPicker_PropertyChanged;
        _tagPicker.PropertyChanged += TagPicker_PropertyChanged;
        TagViewport.Loaded();
    }

    private void TagsList_Unloaded(object sender, RoutedEventArgs args)
    {
        _tagPicker.PropertyChanged -= TagPicker_PropertyChanged;
        _tagViewport?.Unloaded();
    }

    private void TagPicker_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        => UpdatePagedTagCommands();

    private void UpdatePagedTagCommands()
    {
        _moreTagCommand?.NotifyCanExecuteChanged();
        _previousTagCommand?.NotifyCanExecuteChanged();
    }
}
