using KanbanTasker.Services.LaunchExperience;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using Windows.Foundation;

namespace KanbanTasker.WinUI.Views;

public sealed partial class WhatsNewDialog : ContentDialog
{
    public WhatsNewDialog(ReleaseNotesDisplay notes)
    {
        InitializeComponent();
        DataContext = notes;
        if (notes.Previous.Count > 0)
        {
            CurrentOnly.Visibility = Visibility.Collapsed;
            HistoryView.Visibility = Visibility.Visible;
            CloseButtonText = "Close";
        }
    }

    public void SetAvailableSize(Size windowSize)
    {
        // Browsing history keeps the same viewport as sections open and close.
        NotesScroller.Width = Math.Clamp(windowSize.Width - 64, 0, 540);
        var availableHeight = Math.Clamp(windowSize.Height - 200, 0, 620);
        NotesScroller.MaxHeight = availableHeight;
        if (HistoryView.Visibility == Visibility.Visible)
            NotesScroller.Height = availableHeight;
    }
}
