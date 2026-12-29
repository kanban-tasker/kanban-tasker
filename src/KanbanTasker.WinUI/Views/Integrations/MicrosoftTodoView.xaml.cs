using KanbanTasker.Shared.Dto;
using KanbanTasker.Presentation.ViewModels;
using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Views;

public sealed partial class MicrosoftTodoView : Page
{
    private void BackToSettings_Click(object sender, RoutedEventArgs e) =>
        App.Current.ServiceHost.Services.GetRequiredService<KanbanTasker.Shared.Services.INavigationService>()
            .NavigateTo(KanbanTasker.Shared.Enums.NavigationPageKeys.SettingsPage);

    private MicrosoftTodoLayoutMode? _layoutMode;

    public MicrosoftTodoViewModel ViewModel => (MicrosoftTodoViewModel)DataContext;

    public MicrosoftTodoView()
    {
        InitializeComponent();
        DataContext = App.Current.ServiceHost.Services.GetRequiredService<MicrosoftTodoViewModel>();
        Loaded += MicrosoftTodoView_Loaded;
        SizeChanged += MicrosoftTodoView_SizeChanged;
    }

    private async void MicrosoftTodoView_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyResponsiveLayout(GetLayoutMode(ActualWidth));
        if (ViewModel.LoadedCommand is IAsyncRelayCommand command)
        {
            await command.ExecuteAsync(null);
        }
    }

    private void MicrosoftTodoView_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyResponsiveLayout(GetLayoutMode(ActualWidth));
    }

    private static MicrosoftTodoLayoutMode GetLayoutMode(double width)
    {
        return width < 640
            ? MicrosoftTodoLayoutMode.Narrow
            : width < 1000
                ? MicrosoftTodoLayoutMode.Compact
                : MicrosoftTodoLayoutMode.Wide;
    }

    private void ApplyResponsiveLayout(MicrosoftTodoLayoutMode mode)
    {
        var margin = mode switch
        {
            MicrosoftTodoLayoutMode.Wide => new Thickness(24, 8, 24, 32),
            MicrosoftTodoLayoutMode.Compact => new Thickness(20, 8, 20, 28),
            MicrosoftTodoLayoutMode.Narrow => new Thickness(16, 8, 16, 24),
            _ => new Thickness(16, 8, 16, 16)
        };
        var inset = KanbanTasker.WinUI.Helpers.PageContentSpacing.GetHorizontalInset(ActualWidth);
        TodoPageContent.Margin = new Thickness(inset, margin.Top, inset, margin.Bottom);

        if (_layoutMode == mode)
        {
            return;
        }

        _layoutMode = mode;
        TodoPageContent.RowSpacing = mode == MicrosoftTodoLayoutMode.Wide ? 18 : 16;
        ConfigureHeaderLayout(mode);
        ConfigureFilterLayout(mode);
        ConfigureImportSummaryLayout(mode);
        ConfigureTaskContentLayout(mode);
        ConfigureDetailMetadataLayout(mode);
    }

    private void ConfigureHeaderLayout(MicrosoftTodoLayoutMode mode)
    {
        var isWide = mode == MicrosoftTodoLayoutMode.Wide;
        var isNarrow = mode == MicrosoftTodoLayoutMode.Narrow;

        Grid.SetRow(HeaderActions, isWide ? 0 : 1);
        Grid.SetColumn(HeaderActions, isWide ? 1 : 0);
        Grid.SetColumnSpan(HeaderActions, isWide ? 1 : 2);
        HeaderActions.Orientation = isWide ? Orientation.Horizontal : Orientation.Vertical;
        HeaderActions.HorizontalAlignment = isWide ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        HeaderActions.Margin = isWide ? new Thickness(0) : new Thickness(0, 12, 0, 0);

        StatusTextBlock.MaxWidth = isWide ? 520 : double.PositiveInfinity;
        StatusTextBlock.TextTrimming = isWide ? TextTrimming.CharacterEllipsis : TextTrimming.None;
        StatusTextBlock.TextWrapping = isWide ? TextWrapping.NoWrap : TextWrapping.WrapWholeWords;

        foreach (var button in new[] { ConnectButton, ManageConnectionButton, RetryConnectionButton, RefreshButton })
        {
            button.HorizontalAlignment = isNarrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        }
    }

    private void ConfigureFilterLayout(MicrosoftTodoLayoutMode mode)
    {
        var isWide = mode == MicrosoftTodoLayoutMode.Wide;
        var isNarrow = mode == MicrosoftTodoLayoutMode.Narrow;

        FilterGrid.ColumnDefinitions[0].Width = isNarrow
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(isWide ? 220 : 180);
        FilterGrid.ColumnDefinitions[1].Width = isNarrow
            ? new GridLength(0)
            : isWide
                ? new GridLength(320)
                : new GridLength(1, GridUnitType.Star);
        FilterGrid.ColumnDefinitions[2].Width = isWide
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0);

        Grid.SetRow(ListFilterComboBox, 0);
        Grid.SetColumn(ListFilterComboBox, 0);
        Grid.SetColumnSpan(ListFilterComboBox, isNarrow ? 3 : 1);

        Grid.SetRow(TaskSearchTextBox, isNarrow ? 1 : 0);
        Grid.SetColumn(TaskSearchTextBox, isNarrow ? 0 : 1);
        Grid.SetColumnSpan(TaskSearchTextBox, isNarrow ? 3 : mode == MicrosoftTodoLayoutMode.Compact ? 2 : 1);

        Grid.SetRow(FilterToggles, isWide ? 0 : isNarrow ? 2 : 1);
        Grid.SetColumn(FilterToggles, isWide ? 2 : 0);
        Grid.SetColumnSpan(FilterToggles, isWide ? 1 : 3);
        FilterToggles.HorizontalAlignment = isWide ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
    }

    private void ConfigureImportSummaryLayout(MicrosoftTodoLayoutMode mode)
    {
        var isWide = mode == MicrosoftTodoLayoutMode.Wide;
        var isNarrow = mode == MicrosoftTodoLayoutMode.Narrow;

        ImportSummaryGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        ImportSummaryGrid.ColumnDefinitions[1].Width = isNarrow ? new GridLength(0) : GridLength.Auto;
        ImportSummaryGrid.ColumnDefinitions[2].Width = isNarrow ? new GridLength(0) : GridLength.Auto;

        Grid.SetRow(ImportSummaryDescription, 0);
        Grid.SetColumn(ImportSummaryDescription, 0);
        Grid.SetColumnSpan(ImportSummaryDescription, isWide ? 1 : 3);

        Grid.SetRow(SelectedCountBadge, isWide ? 0 : 1);
        Grid.SetColumn(SelectedCountBadge, isWide ? 1 : 0);
        Grid.SetColumnSpan(SelectedCountBadge, isNarrow ? 3 : 1);
        SelectedCountBadge.HorizontalAlignment = isNarrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;

        Grid.SetRow(ImportSummaryActions, isWide ? 0 : isNarrow ? 2 : 1);
        Grid.SetColumn(ImportSummaryActions, isWide ? 2 : isNarrow ? 0 : 1);
        Grid.SetColumnSpan(ImportSummaryActions, isNarrow ? 3 : mode == MicrosoftTodoLayoutMode.Compact ? 2 : 1);
        ImportSummaryActions.Orientation = isNarrow ? Orientation.Vertical : Orientation.Horizontal;
        ImportSummaryActions.HorizontalAlignment = isNarrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;

        ImportSelectedButton.HorizontalAlignment = isNarrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        ClearSelectionButton.HorizontalAlignment = isNarrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
    }

    private void ConfigureTaskContentLayout(MicrosoftTodoLayoutMode mode)
    {
        var isWide = mode == MicrosoftTodoLayoutMode.Wide;

        TaskContentGrid.ColumnSpacing = isWide ? 16 : 0;
        TaskContentGrid.RowSpacing = isWide ? 0 : 16;
        TaskListColumn.Width = new GridLength(isWide ? 2 : 1, GridUnitType.Star);
        TaskDetailColumn.Width = isWide ? new GridLength(420) : new GridLength(0);
        TaskDetailRow.Height = isWide ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        TaskListRow.Height = isWide ? new GridLength(0) : new GridLength(1, GridUnitType.Star);

        Grid.SetRow(TaskListRegion, isWide ? 0 : 1);
        Grid.SetColumn(TaskListRegion, 0);
        Grid.SetRowSpan(TaskListRegion, isWide ? 2 : 1);
        Grid.SetColumnSpan(TaskListRegion, isWide ? 1 : 2);

        Grid.SetRow(SelectedTaskPanel, 0);
        Grid.SetColumn(SelectedTaskPanel, isWide ? 1 : 0);
        Grid.SetColumnSpan(SelectedTaskPanel, isWide ? 1 : 2);
        SelectedTaskPanel.MaxHeight = mode switch
        {
            MicrosoftTodoLayoutMode.Wide => double.PositiveInfinity,
            MicrosoftTodoLayoutMode.Compact => 320,
            MicrosoftTodoLayoutMode.Narrow => 240,
            _ => 240
        };

        Grid.SetRow(EmptyDetailsPanelHost, 0);
        Grid.SetColumn(EmptyDetailsPanelHost, 1);
        EmptyDetailsPanelHost.Visibility = isWide ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ConfigureDetailMetadataLayout(MicrosoftTodoLayoutMode mode)
    {
        var isWide = mode == MicrosoftTodoLayoutMode.Wide;
        DetailMetadataGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        DetailMetadataGrid.ColumnDefinitions[1].Width = isWide
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0);

        ConfigureMetadataPosition(DueMetadata, 0, 0);
        ConfigureMetadataPosition(ChecklistMetadata, isWide ? 0 : 1, isWide ? 1 : 0);
        ConfigureMetadataPosition(StatusMetadata, isWide ? 1 : 2, 0);
        ConfigureMetadataPosition(CategoriesMetadata, isWide ? 1 : 3, isWide ? 1 : 0);
    }

    private static void ConfigureMetadataPosition(FrameworkElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
    }

    private void TodoTasksListView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is MicrosoftTodoTaskItemViewModel item)
        {
            ViewModel.SelectedTask = item.Task;
        }
    }

    private async void AddToKanbanButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.CanImport || ViewModel.SelectedTask == null)
        {
            return;
        }

        var options = await ShowAddOptionsDialogAsync("Import Microsoft To Do task", ViewModel.SelectedTask.Title);
        if (options == null)
        {
            return;
        }

        await ViewModel.AddToKanbanAsync(ViewModel.SelectedTask, options);
    }

    private async void CopySelectedButton_Click(object sender, RoutedEventArgs e)
    {
        await AddSelectedAsync();
    }

    private async void ManageConnectionButton_Click(object sender, RoutedEventArgs e)
    {
        var accountText = string.IsNullOrWhiteSpace(ViewModel.AccountText)
            ? "Microsoft To Do"
            : ViewModel.AccountText;

        var content = new StackPanel
        {
            Spacing = 12
        };

        content.Children.Add(new TextBlock
        {
            Text = accountText,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.WrapWholeWords
        });

        content.Children.Add(new TextBlock
        {
            Text = "Disconnecting only stops Kanban Tasker from browsing and importing Microsoft To Do tasks. Imported Kanban tasks and Kanban sign-in methods are not changed.",
            TextWrapping = TextWrapping.WrapWholeWords
        });

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Microsoft To Do connection",
            Content = content,
            PrimaryButtonText = "Disconnect",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await ConfirmDisconnectAsync();
        }
    }

    private async Task ConfirmDisconnectAsync()
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Disconnect Microsoft To Do?",
            Content = "Kanban Tasker will stop accessing this Microsoft To Do account for imports. Imported Kanban tasks stay in Kanban.",
            PrimaryButtonText = "Disconnect",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.DisconnectAsync();
        }
    }

    private async void ImportTaskButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.CanImport || sender is not Button { Tag: MicrosoftTodoTaskCacheDto task })
        {
            return;
        }

        ViewModel.SelectedTask = task;
        var options = await ShowAddOptionsDialogAsync("Import Microsoft To Do task", task.Title);
        if (options == null)
        {
            return;
        }

        await ViewModel.AddToKanbanAsync(task, options);
    }

    private void ClearSelectionButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ClearSelectionCommand.Execute(null);
    }

    private async Task AddSelectedAsync()
    {
        if (!ViewModel.CanImport || ViewModel.SelectedTasks.Count == 0)
        {
            return;
        }

        var options = await ShowAddOptionsDialogAsync("Import selected To Do tasks", $"{ViewModel.SelectedTasks.Count} task(s) selected");
        if (options == null)
        {
            return;
        }

        await ViewModel.AddSelectedToKanbanAsync(options);
    }

    private async Task<MicrosoftTodoAddOptions?> ShowAddOptionsDialogAsync(string title, string description)
    {
        if (ViewModel.UsesDestinationPaging) await ViewModel.SearchWorkspacesCommand.ExecuteAsync(null);
        var updatingDestinations = false;
        var dialogClosed = false;
        ContentDialog? activeDialog = null;
        DestinationChoicePicker? cloudWorkspacePicker = null;
        DestinationChoicePicker? cloudBoardPicker = null;
        var workspacePicker = new ComboBox
        {
            Header = "Workspace",
            DisplayMemberPath = "Name",
            ItemsSource = ViewModel.UsesDestinationPaging ? null : ViewModel.Workspaces,
            SelectedItem = ViewModel.UsesDestinationPaging ? null : ViewModel.DefaultWorkspace
        };
        var boardPicker = new ComboBox
        {
            Header = "Board",
            DisplayMemberPath = "Name",
            ItemsSource = ViewModel.UsesDestinationPaging ? null : ViewModel.Boards,
            SelectedItem = ViewModel.UsesDestinationPaging ? null : ViewModel.DefaultBoard
        };
        var columnPicker = new ComboBox
        {
            Header = "Column",
            ItemsSource = ViewModel.UsesDestinationPaging ? null : ViewModel.ColumnOptions,
            SelectedItem = ViewModel.UsesDestinationPaging ? null : ViewModel.ColumnOptions.Contains(ViewModel.DefaultColumn)
                ? ViewModel.DefaultColumn
                : ViewModel.ColumnOptions.FirstOrDefault()
        };
        var priorityPicker = new ComboBox
        {
            Header = "Kanban priority",
            ItemsSource = ViewModel.Priorities,
            SelectedItem = ViewModel.DefaultPriority
        };
        var mapImportantToggle = new ToggleSwitch
        {
            Header = "Map important tasks to High priority",
            IsOn = ViewModel.MapImportantToHigh,
            OffContent = "Off",
            OnContent = "On"
        };
        var preserveDatesToggle = new ToggleSwitch
        {
            Header = "Preserve To Do dates and reminders",
            IsOn = ViewModel.PreserveDates,
            OffContent = "Off",
            OnContent = "On"
        };
        var cloudColumnPicker = new KanbanTasker.WinUI.Controls.ConfiguredColumnPickerControl { Picker = ViewModel.DestinationColumns };
        if (!ViewModel.UsesDestinationPaging)
        {
            workspacePicker.SelectionChanged += async (_, _) =>
            {
                if (updatingDestinations || dialogClosed) return;
                var selectedWorkspace = workspacePicker.SelectedItem as WorkspaceDto;
                await ViewModel.LoadBoardsAsync(selectedWorkspace);
                boardPicker.ItemsSource = ViewModel.Boards;
                boardPicker.SelectedItem = ViewModel.DefaultBoard ?? ViewModel.Boards.FirstOrDefault();
                await ViewModel.LoadColumnsAsync(selectedWorkspace, boardPicker.SelectedItem as BoardDto);
                columnPicker.SelectedItem = ViewModel.ColumnOptions.Contains(ViewModel.DefaultColumn)
                    ? ViewModel.DefaultColumn
                    : ViewModel.ColumnOptions.FirstOrDefault();
            };
            boardPicker.SelectionChanged += async (_, _) =>
            {
                if (updatingDestinations || dialogClosed) return;
                await ViewModel.LoadColumnsAsync(workspacePicker.SelectedItem as WorkspaceDto, boardPicker.SelectedItem as BoardDto);
                columnPicker.SelectedItem = ViewModel.ColumnOptions.Contains(ViewModel.DefaultColumn)
                    ? ViewModel.DefaultColumn
                    : ViewModel.ColumnOptions.FirstOrDefault();
            };
        }
        cloudColumnPicker.SetBinding(KanbanTasker.WinUI.Controls.ConfiguredColumnPickerControl.SelectedNameProperty,
            new Microsoft.UI.Xaml.Data.Binding { Source = ViewModel.DestinationColumns, Path = new PropertyPath("SelectedName"),
                Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay });
        cloudColumnPicker.RefreshRequested += async (_, _) => await UpdateDestinationsAsync(async () =>
        { ViewModel.ColumnSearch = cloudColumnPicker.Query; await ViewModel.SearchColumnsCommand.ExecuteAsync(null); });
        columnPicker.SelectionChanged += (_, _) =>
        {
            UpdateImportAvailability();
        };

        void UpdateImportAvailability()
        {
            if (activeDialog is not null)
                activeDialog.IsPrimaryButtonEnabled = !updatingDestinations &&
                    (ViewModel.UsesDestinationPaging
                        ? ViewModel.DefaultWorkspace is not null && ViewModel.DefaultBoard is not null &&
                          ViewModel.DestinationDiscoveryReady
                        : workspacePicker.SelectedItem is WorkspaceDto && boardPicker.SelectedItem is BoardDto) &&
                    (ViewModel.UsesDestinationPaging ? ViewModel.DestinationColumns.IsReady : columnPicker.SelectedItem is string);
        }

        async Task UpdateDestinationsAsync(Func<Task> action)
        {
            if (updatingDestinations || dialogClosed) return;
            updatingDestinations = true;
            workspacePicker.IsEnabled = boardPicker.IsEnabled = columnPicker.IsEnabled = false;
            cloudColumnPicker.IsEnabled = false;
            UpdateImportAvailability();
            try
            {
                await action();
                if (dialogClosed) return;
            }
            finally
            {
                updatingDestinations = false;
                if (!dialogClosed)
                {
                    workspacePicker.IsEnabled = boardPicker.IsEnabled = columnPicker.IsEnabled = true;
                    cloudColumnPicker.IsEnabled = true;
                    cloudWorkspacePicker?.UpdateState();
                    cloudBoardPicker?.UpdateState();
                    UpdateImportAvailability();
                }
            }
        }

        if (ViewModel.UsesDestinationPaging)
        {
            cloudWorkspacePicker = CreateDestinationChoicePicker(true, UpdateDestinationsAsync);
            cloudBoardPicker = CreateDestinationChoicePicker(false, UpdateDestinationsAsync);
        }

        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock
        {
            Text = $"{description}\n\nImport creates independent Kanban tasks. Future edits in Kanban and Microsoft To Do stay separate.",
            TextWrapping = TextWrapping.WrapWholeWords
        });
        content.Children.Add(cloudWorkspacePicker?.Element ?? workspacePicker);
        var destinationError = new TextBlock { TextWrapping = TextWrapping.WrapWholeWords };
        destinationError.SetBinding(TextBlock.TextProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = ViewModel, Path = new PropertyPath(nameof(ViewModel.DestinationError))
        });
        content.Children.Add(destinationError);
        content.Children.Add(cloudBoardPicker?.Element ?? boardPicker);
        content.Children.Add(ViewModel.UsesDestinationPaging ? cloudColumnPicker : columnPicker);
        content.Children.Add(priorityPicker);
        content.Children.Add(mapImportantToggle);
        content.Children.Add(preserveDatesToggle);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = new ScrollViewer { Content = content, MaxHeight = 600 },
            PrimaryButtonText = "Import",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };
        activeDialog = dialog;
        if (ViewModel.UsesDestinationPaging) UpdateImportAvailability();

        System.ComponentModel.PropertyChangedEventHandler columnStateChanged = (_, _) => UpdateImportAvailability();
        ViewModel.DestinationColumns.PropertyChanged += columnStateChanged;
        ViewModel.WorkspacePages.PropertyChanged += columnStateChanged;
        ViewModel.BoardPages.PropertyChanged += columnStateChanged;
        var result = ContentDialogResult.None;
        try { result = await dialog.ShowAsync(); }
        finally
        {
            dialogClosed = true;
            ViewModel.DestinationColumns.PropertyChanged -= columnStateChanged;
            ViewModel.WorkspacePages.PropertyChanged -= columnStateChanged;
            ViewModel.BoardPages.PropertyChanged -= columnStateChanged;
            cloudWorkspacePicker?.Dispose(); cloudBoardPicker?.Dispose();
            if (ViewModel.UsesDestinationPaging && result != ContentDialogResult.Primary) ViewModel.CancelDestinationReads();
        }
        var workspace = ViewModel.UsesDestinationPaging ? ViewModel.DefaultWorkspace : workspacePicker.SelectedItem as WorkspaceDto;
        var board = ViewModel.UsesDestinationPaging ? ViewModel.DefaultBoard : boardPicker.SelectedItem as BoardDto;
        if (result != ContentDialogResult.Primary || workspace is null || board is null)
        {
            return null;
        }

        return new MicrosoftTodoAddOptions
        {
            WorkspaceId = workspace.Id,
            BoardId = board.Id,
            ColumnName = ViewModel.UsesDestinationPaging ? ViewModel.DestinationColumns.SelectedName ?? string.Empty
                : (string?)columnPicker.SelectedItem ?? string.Empty,
            Priority = (string?)priorityPicker.SelectedItem ?? "None",
            MapImportantToHigh = mapImportantToggle.IsOn,
            PreserveDates = preserveDatesToggle.IsOn
        };
    }

    private enum MicrosoftTodoLayoutMode
    {
        Wide,
        Compact,
        Narrow
    }
}
