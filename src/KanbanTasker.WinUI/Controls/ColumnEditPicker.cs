using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using KanbanTasker.WinUI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace KanbanTasker.WinUI.Controls;

/// <summary>A virtualized column dropdown with reversible reads driven by normal scrolling.</summary>
internal sealed class ColumnEditPicker : UserControl, IDisposable
{
    private readonly ColumnOrderEditSession _editor;

    private readonly TextBlock _label = new()
    {
        Text = "Choose a column",
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    private readonly TextBlock _status = new()
    {
        TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed
    };

    private readonly ListView _rows;
    private readonly Flyout _flyout;
    private readonly Button _button;
    private readonly AsyncRelayCommand _more;
    private readonly AsyncRelayCommand _previous;
    private readonly ReversibleListViewport _viewport;
    private bool _open;
    private bool _disposed;

    public ColumnEditPicker(ColumnOrderEditSession editor)
    {
        _editor = editor;

        _rows = new ListView
        {
            ItemsSource = editor.Pages.Items,
            DisplayMemberPath = nameof(BoardColumnSummaryDto.Name),
            SelectionMode = ListViewSelectionMode.Single,
            IsItemClickEnabled = true,
            MaxHeight = 300
        };

        AutomationProperties.SetName(_rows, "Columns");
        AutomationProperties.SetLiveSetting(_status, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);

        _flyout = new Flyout
        {
            Content = new StackPanel
            {
                Spacing = 8,
                Children = { _rows, _status }
            },
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft
        };

        var buttonContent = new Grid();
        buttonContent.ColumnDefinitions.Add(new()
        {
            Width = new GridLength(1, GridUnitType.Star)
        });
        buttonContent.ColumnDefinitions.Add(new()
        {
            Width = GridLength.Auto
        });
        buttonContent.Children.Add(_label);

        var arrow = new FontIcon
        {
            Glyph = "\uE70D",
            FontSize = 12,
            Margin = new Thickness(12, 0, 0, 0)
        };

        Grid.SetColumn(arrow, 1);
        buttonContent.Children.Add(arrow);

        _button = new Button
        {
            Content = buttonContent,
            Flyout = _flyout,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };

        Content = new StackPanel
        {
            Spacing = 8,
            Children = { new TextBlock { Text = "Column" }, _button }
        };

        _more = new(() => BrowseAsync(editor.LoadMoreAsync), () => _open && !_disposed && editor.CanLoadMore);
        _previous = new(() => BrowseAsync(editor.LoadPreviousAsync), () => _open && !_disposed && editor.CanLoadPrevious);
        IncrementalScroll.SetCommand(_rows, _more);
        IncrementalScroll.SetPreviousCommand(_rows, _previous);

        _viewport = new(_rows, row => (row as BoardColumnSummaryDto)?.Id,
            () => editor.VisibleColumnId, editor.CaptureViewport, () => _open && !_disposed);

        _flyout.Opened += FlyoutOpened;
        _flyout.Closed += FlyoutClosed;
        _rows.Loaded += RowsLoaded;
        _rows.Unloaded += RowsUnloaded;
        _rows.ItemClick += RowClicked;
        _rows.KeyDown += RowsKeyDown;
    }

    public event EventHandler? SelectionChanged;

    public Func<Func<Task>, Task>? ReadColumnsAsync
    {
        private get; set;
    }

    public BoardColumnSummaryDto? SelectedColumn => _editor.SelectedColumn;

    public void Refresh(bool enabled)
    {
        _button.IsEnabled = enabled;
        _label.Text = SelectedColumn?.Name ?? "Choose a column";
        AutomationProperties.SetName(_button, $"Column, {_label.Text}");

        _status.Text = enabled ? _editor.Error : "Loading columns…";
        if (enabled && _editor.Pages.HasError)
        {
            _status.Text += " Close and reopen this list to try again.";
        }

        _status.Visibility = string.IsNullOrEmpty(_status.Text) ? Visibility.Collapsed : Visibility.Visible;
        IncrementalScroll.SetHasError(_rows, _editor.Pages.HasError || !string.IsNullOrEmpty(_editor.Error));

        _more.NotifyCanExecuteChanged();
        _previous.NotifyCanExecuteChanged();
    }

    private async Task BrowseAsync(Func<Task> read)
    {
        if (!_open || _disposed || ReadColumnsAsync is not { } readColumns)
        {
            return;
        }

        await readColumns(read);

        if (_open && !_disposed)
        {
            _viewport.WindowChanged(() => _open && !_disposed);
        }
    }

    private async void FlyoutOpened(object? sender, object args)
    {
        _open = true;
        _rows.Width = Math.Min(Math.Max(180, _button.ActualWidth), Math.Max(180, XamlRoot.Size.Width - 48));
        _status.Width = _rows.Width;
        _viewport.Loaded();

        if (_editor.Pages.HasError)
        {
            await BrowseAsync(_editor.RetryAsync);
        }

        if (!_open || _disposed)
        {
            return;
        }

        _rows.SelectedItem = SelectedColumn;

        if (SelectedColumn is { } selected && _rows.Items.Contains(selected))
        {
            _rows.ScrollIntoView(selected);
            _rows.UpdateLayout();

            if (_rows.ContainerFromItem(selected) is ListViewItem item)
            {
                item.Focus(FocusState.Programmatic);
            }
            else
            {
                _rows.Focus(FocusState.Programmatic);
            }
        }
        else
        {
            _rows.Focus(FocusState.Programmatic);
        }
    }

    private void FlyoutClosed(object? sender, object args)
    {
        _open = false;
        _viewport.Unloaded();
    }

    private void RowsLoaded(object sender, RoutedEventArgs args)
    {
        if (_open)
        {
            _viewport.Loaded();
        }
    }

    private void RowsUnloaded(object sender, RoutedEventArgs args) => _viewport.Unloaded();

    private void RowClicked(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is BoardColumnSummaryDto row)
        {
            ChooseColumn(row);
        }
    }

    private void RowsKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key is not (VirtualKey.Enter or VirtualKey.Space)
            || _rows.SelectedItem is not BoardColumnSummaryDto row)
        {
            return;
        }

        args.Handled = true;
        ChooseColumn(row);
    }

    private void ChooseColumn(BoardColumnSummaryDto row)
    {
        if (!_open || _disposed || !_editor.SelectColumn(row))
        {
            return;
        }

        Refresh(true);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        _flyout.Hide();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _flyout.Hide();
        _viewport.Unloaded();
        IncrementalScroll.SetCommand(_rows, null);
        IncrementalScroll.SetPreviousCommand(_rows, null);
        _rows.ItemsSource = null;

        _flyout.Opened -= FlyoutOpened;
        _flyout.Closed -= FlyoutClosed;
        _rows.Loaded -= RowsLoaded;
        _rows.Unloaded -= RowsUnloaded;
        _rows.ItemClick -= RowClicked;
        _rows.KeyDown -= RowsKeyDown;

        ReadColumnsAsync = null;
    }
}
