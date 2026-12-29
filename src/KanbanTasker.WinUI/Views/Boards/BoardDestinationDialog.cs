using System;
using System.ComponentModel;
using System.Threading.Tasks;
using KanbanTasker.Presentation.Paging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace KanbanTasker.WinUI.Views;

/// <summary>Presentation-only bounded selector; mutation remains in the board view model.</summary>
public sealed class BoardDestinationDialog : ContentDialog
{
    private readonly BoardDestinationPicker _picker;
    private readonly AutoSuggestBox _search = new() { PlaceholderText = "Search all destinations", QueryIcon = new SymbolIcon(Symbol.Find) };
    private readonly ListView _choices = new() { DisplayMemberPath = nameof(BoardDestinationChoice.Name), MaxHeight = 360, MinHeight = 120 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _more = new() { Content = "Next" };
    private readonly Button _earlier = new() { Content = "Earlier" };
    private readonly Button _beginning = new() { Content = "Beginning" };
    private readonly Button _refresh = new() { Content = "Retry" };
    private readonly TextBlock _selected = new() { TextWrapping = TextWrapping.Wrap };

    public BoardDestinationChoice? Selection
    {
        get; private set;
    }

    public BoardDestinationDialog(BoardDestinationPicker picker, bool lists)
    {
        Behaviors.DialogTheme.SetFollowWindow(this, true);
        _picker = picker;
        Title = lists ? "Copy task to list" : "Move task to column";
        PrimaryButtonText = lists ? "Copy" : "Move";
        CloseButtonText = "Cancel";
        IsPrimaryButtonEnabled = false;
        _choices.ItemsSource = picker.Results.Items;

        var panel = new StackPanel { Spacing = 12, MinWidth = 280, MaxWidth = 560 };
        panel.Children.Add(_search);
        panel.Children.Add(_choices);
        panel.Children.Add(_status);
        panel.Children.Add(_selected);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(_more);
        actions.Children.Add(_earlier);
        actions.Children.Add(_beginning);
        actions.Children.Add(_refresh);
        panel.Children.Add(actions);
        Content = panel;
        _search.QuerySubmitted += SearchSubmitted;
        _choices.SelectionChanged += (_, _) =>
        {
            if (_choices.SelectedItem is BoardDestinationChoice choice)
                picker.TrySelect(choice);

            UpdateState();
        };
        _more.Click += async (_, _) => await picker.LoadMoreAsync();
        _earlier.Click += async (_, _) => await picker.LoadPreviousAsync();
        _beginning.Click += async (_, _) => await picker.LoadBeginningAsync();
        _refresh.Click += async (_, _) => await picker.Results.RefreshAsync();
        Loaded += async (_, _) => await SearchAsync();
        picker.Results.PropertyChanged += ResultsChanged;
        Closed += (_, _) => picker.Results.PropertyChanged -= ResultsChanged;
        PrimaryButtonClick += (_, args) =>
        {
            if (picker.SelectedChoice is not BoardDestinationChoice choice || !picker.CanSelect(choice))
            {
                args.Cancel = true;
                return;
            }

            Selection = choice;
        };
    }

    private async void SearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args) => await SearchAsync();

    private Task SearchAsync() => _picker.SearchAsync(_search.Text);

    private void ResultsChanged(object? sender, PropertyChangedEventArgs args) => UpdateState();

    private void UpdateState()
    {
        var results = _picker.Results;
        _more.IsEnabled = results.CanLoadMore;
        _earlier.IsEnabled = results.CanLoadPrevious;
        _beginning.IsEnabled = !results.IsLoading && _picker.IsCurrent;
        _refresh.IsEnabled = !results.IsLoading;
        IsPrimaryButtonEnabled = _picker.SelectedChoice is BoardDestinationChoice choice && _picker.CanSelect(choice);
        _selected.Text = IsPrimaryButtonEnabled ? $"Selected: {_picker.SelectedChoice!.Name}" : string.Empty;
        _status.Text = !_picker.IsCurrent ? "The account or workspace changed. Close this selector."
            : results.HasError ? results.Error
            : results.IsLoading ? "Loading destinations…"
            : results.TotalCount is long count ? $"Showing {results.Items.Count:N0} of {count:N0} matching destinations"
            : string.Empty;
    }
}
