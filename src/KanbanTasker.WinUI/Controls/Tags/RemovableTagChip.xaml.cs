using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KanbanTasker.WinUI.Controls.Tags;

public sealed partial class RemovableTagChip : UserControl
{
    public RemovableTagChip() => InitializeComponent();

    public event RoutedEventHandler? RemoveRequested;

    private void OnRemove(object sender, RoutedEventArgs args) => RemoveRequested?.Invoke(this, args);
}
