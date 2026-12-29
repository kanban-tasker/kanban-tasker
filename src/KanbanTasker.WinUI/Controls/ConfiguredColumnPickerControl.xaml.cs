using System;
using System.ComponentModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using KanbanTasker.WinUI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KanbanTasker.WinUI.Controls;

public sealed partial class ConfiguredColumnPickerControl : UserControl
{
    private ConfiguredColumnPicker? _attached;
    private ReversibleListViewport? _viewport;
    private bool _flyoutOpen;
    private readonly AsyncRelayCommand _more;
    private readonly AsyncRelayCommand _previous;

    public ConfiguredColumnPickerControl()
    {
        InitializeComponent();

        _more = new(async () =>
        {
            if (Picker is { } picker)
                await picker.LoadMoreAsync();
        }, () => Picker?.CanLoadMore == true);

        _previous = new(async () =>
        {
            if (Picker is { } picker)
                await picker.LoadPreviousAsync();
        }, () => Picker?.CanLoadPrevious == true);

        SearchBox.SetBinding(TextBox.TextProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = this,
            Path = new PropertyPath(nameof(Query)),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay,
            UpdateSourceTrigger = Microsoft.UI.Xaml.Data.UpdateSourceTrigger.PropertyChanged
        });

        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
    }

    public static readonly DependencyProperty PickerProperty = DependencyProperty.Register(nameof(Picker), typeof(ConfiguredColumnPicker),
        typeof(ConfiguredColumnPickerControl), new PropertyMetadata(null, (source, _) => ((ConfiguredColumnPickerControl)source).Attach()));

    public ConfiguredColumnPicker? Picker
    {
        get => (ConfiguredColumnPicker?)GetValue(PickerProperty);
        set => SetValue(PickerProperty, value);
    }

    public static readonly DependencyProperty SelectedNameProperty = DependencyProperty.Register(nameof(SelectedName), typeof(string),
        typeof(ConfiguredColumnPickerControl), new PropertyMetadata(null, (source, _) => ((ConfiguredColumnPickerControl)source).UpdateState()));

    public string? SelectedName
    {
        get => (string?)GetValue(SelectedNameProperty);
        set => SetValue(SelectedNameProperty, value);
    }

    public static readonly DependencyProperty QueryProperty = DependencyProperty.Register(nameof(Query), typeof(string),
        typeof(ConfiguredColumnPickerControl), new PropertyMetadata(string.Empty));

    public string Query
    {
        get => (string)GetValue(QueryProperty);
        set => SetValue(QueryProperty, value);
    }

    public static readonly DependencyProperty RefreshCommandProperty = DependencyProperty.Register(nameof(RefreshCommand), typeof(ICommand),
        typeof(ConfiguredColumnPickerControl), new PropertyMetadata(null));

    public ICommand? RefreshCommand
    {
        get => (ICommand?)GetValue(RefreshCommandProperty);
        set => SetValue(RefreshCommandProperty, value);
    }

    public event EventHandler? RefreshRequested;

    private void Attach()
    {
        Detach();

        if (!IsLoaded || Picker is not { } picker)
        {
            return;
        }

        _attached = picker;

        picker.PropertyChanged += Picker_PropertyChanged;
        picker.WindowChanged += Picker_WindowChanged;
        ColumnRows.ItemsSource = picker.Window.Items;
        IncrementalScroll.SetCommand(ColumnRows, _more);
        IncrementalScroll.SetPreviousCommand(ColumnRows, _previous);

        _viewport = new(ColumnRows, row => (row as ConfiguredColumnDto)?.Id,
            () => picker.VisibleColumnId, picker.CaptureViewport, () => _flyoutOpen && ReferenceEquals(_attached, picker) && picker.OwnsWindow(picker.WindowGeneration));

        UpdateState();
    }

    private void Detach()
    {
        _viewport?.Unloaded();
        _viewport = null;

        if (_attached is { } picker)
        {
            picker.PropertyChanged -= Picker_PropertyChanged;
            picker.WindowChanged -= Picker_WindowChanged;
        }

        _attached = null;
        IncrementalScroll.SetCommand(ColumnRows, null);
        IncrementalScroll.SetPreviousCommand(ColumnRows, null);
    }

    private void Picker_PropertyChanged(object? sender, PropertyChangedEventArgs args) => UpdateState();

    private void Picker_WindowChanged(object? sender, EventArgs args)
    {
        if (_attached is not { } picker)
        {
            return;
        }

        var generation = picker.WindowGeneration;
        _viewport?.WindowChanged(() => ReferenceEquals(_attached, picker) && picker.OwnsWindow(generation));
    }

    private void UpdateState()
    {
        if (SelectionLabel is null)
        {
            return;
        }

        SelectionLabel.Text = SelectedName ?? Picker?.SelectedName ?? "Choose a column";

        PreviousButton.IsEnabled = Picker?.CanLoadPrevious == true;
        MoreButton.IsEnabled = Picker?.CanLoadMore == true;
        CountLabel.Text = Picker?.IsLoading == true ? "Loading columns…" : Picker?.CountText ?? string.Empty;
        ErrorLabel.Text = Picker?.Error ?? string.Empty;
        IncrementalScroll.SetHasError(ColumnRows, !string.IsNullOrEmpty(Picker?.Error));
        _more?.NotifyCanExecuteChanged();
        _previous?.NotifyCanExecuteChanged();
    }

    private void ColumnRows_ItemClick(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is not ConfiguredColumnDto row || Picker?.TrySelect(row) != true)
        {
            return;
        }

        // Only an explicit accepted choice updates the unsaved caller draft.
        SelectedName = row.Name;
        ChoicesFlyout.Hide();
    }

    private async void Previous_Click(object sender, RoutedEventArgs args)
    {
        if (Picker is { } picker)
            await picker.LoadPreviousAsync();
    }

    private async void More_Click(object sender, RoutedEventArgs args)
    {
        if (Picker is { } picker)
            await picker.LoadMoreAsync();
    }

    private void Refresh_Click(object sender, RoutedEventArgs args)
    {
        if (RefreshCommand?.CanExecute(null) == true)
        {
            RefreshCommand.Execute(null);
        }
        else if (RefreshCommand is null)
        {
            RefreshRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ChoicesFlyout_Opened(object sender, object args)
    {
        _flyoutOpen = true;
        _viewport?.Loaded();
    }

    private void ChoicesFlyout_Closed(object sender, object args)
    {
        _flyoutOpen = false;
        _viewport?.Unloaded();
    }

    private void ColumnRows_Loaded(object sender, RoutedEventArgs args)
    {
        if (_flyoutOpen)
            _viewport?.Loaded();
    }

    private void ColumnRows_Unloaded(object sender, RoutedEventArgs args) => _viewport?.Unloaded();
}
