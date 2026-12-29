using System;
using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Shared.Dto;
using KanbanTasker.WinUI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Views;

public sealed partial class MicrosoftTodoView
{
    // Both discovery pickers belong to this dialog; local ComboBoxes remain separate.
    private sealed record DestinationChoicePicker(UIElement Element, Action UpdateState, Action Detach) : IDisposable
    {
        public void Dispose() => Detach();
    }

    private DestinationChoicePicker CreateDestinationChoicePicker(bool workspace, Func<Func<Task>, Task> update)
    {
        var label = workspace ? "workspace" : "board";
        var button = new Button
        {
            MinHeight = 44,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"Choose a Kanban {label}");

        var flyout = new Flyout();
        button.Flyout = flyout;

        var panel = new StackPanel { Width = 280, Spacing = 8 };
        flyout.Content = panel;

        var query = new TextBox { Header = $"Find a {label}", Text = workspace ? ViewModel.WorkspaceSearch : ViewModel.BoardSearch };
        var search = new Button { Content = "Search / refresh", MinHeight = 44 };
        var rows = new ListView
        {
            Height = 240,
            IsItemClickEnabled = true,
            SelectionMode = ListViewSelectionMode.Single,
            ItemsSource = workspace ? (object)ViewModel.Workspaces : ViewModel.Boards,
            ItemsPanel = (ItemsPanelTemplate)XamlReader.Load("<ItemsPanelTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><ItemsStackPanel /></ItemsPanelTemplate>"),
            ItemTemplate = (DataTemplate)XamlReader.Load("<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><TextBlock Text='{Binding Name}' MinHeight='44' VerticalAlignment='Center' /></DataTemplate>")
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(rows, $"Matching Kanban {label}s");

        var earlier = new Button { Content = $"Earlier {label}s", MinHeight = 44 };
        var more = new Button { Content = $"More {label}s", MinHeight = 44 };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(earlier);
        actions.Children.Add(more);

        var count = new TextBlock();
        var error = new TextBlock { TextWrapping = TextWrapping.WrapWholeWords };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(count, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(error, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        panel.Children.Add(query);
        panel.Children.Add(search);
        panel.Children.Add(rows);
        panel.Children.Add(actions);
        panel.Children.Add(count);
        panel.Children.Add(error);

        var next = workspace ? ViewModel.MoreWorkspacesCommand : ViewModel.MoreBoardsCommand;
        var previous = workspace ? ViewModel.PreviousWorkspacesCommand : ViewModel.PreviousBoardsCommand;
        var refresh = workspace ? ViewModel.SearchWorkspacesCommand : ViewModel.SearchBoardsCommand;
        var state = workspace ? (INotifyPropertyChanged)ViewModel.WorkspacePages : ViewModel.BoardPages;
        var open = false;
        var closed = false;
        var shownWorkspace = ViewModel.DefaultWorkspace?.Id;
        long Generation() => workspace ? ViewModel.DestinationWorkspaceGeneration : ViewModel.DestinationBoardGeneration;
        bool Current(long generation) => !closed && (workspace ? ViewModel.OwnsDestinationWorkspaceWindow(generation) : ViewModel.OwnsDestinationBoardWindow(generation));

        var viewport = new ReversibleListViewport(rows, row => row is WorkspaceDto w ? w.Id : (row as BoardDto)?.Id,
            () => workspace ? ViewModel.VisibleDestinationWorkspaceId : ViewModel.VisibleDestinationBoardId,
            id =>
            {
                if (workspace)
                    ViewModel.RememberDestinationWorkspace(id);
                else
                    ViewModel.RememberDestinationBoard(id);
            },
            () => open && Current(Generation()));
        void UpdateState()
        {
            if (!workspace && shownWorkspace != ViewModel.DefaultWorkspace?.Id)
            {
                shownWorkspace = ViewModel.DefaultWorkspace?.Id;
                query.Text = ViewModel.BoardSearch;
            }

            button.Content = workspace ? ViewModel.DefaultWorkspace?.Name ?? "Choose a workspace" : ViewModel.DefaultBoard?.Name ?? "Choose a board";

            var loading = workspace ? ViewModel.WorkspacePages.IsLoading : ViewModel.BoardPages.IsLoading;
            var total = workspace ? ViewModel.WorkspacePages.TotalCount : ViewModel.BoardPages.TotalCount;
            var retained = workspace ? ViewModel.Workspaces.Count : ViewModel.Boards.Count;
            count.Text = total is long full ? $"{retained:N0} of {full:N0} matching {label}s retained" : loading ? $"Loading {label}s…" : string.Empty;
            error.Text = workspace ? ViewModel.WorkspacePages.Error : ViewModel.BoardPages.Error;
            search.IsEnabled = !loading;
            earlier.IsEnabled = previous.CanExecute(null);
            more.IsEnabled = next.CanExecute(null);
            IncrementalScroll.SetHasError(rows, error.Text.Length > 0);
        }

        async Task Choose(object item)
        {
            if (closed)
                return;

            await update(() => workspace ? ViewModel.LoadBoardsAsync(item as WorkspaceDto)
                : ViewModel.LoadColumnsAsync(ViewModel.DefaultWorkspace, item as BoardDto));

            if (!closed)
            {
                UpdateState();
                flyout.Hide();
            }
        }

        rows.ItemClick += async (_, args) => await Choose(args.ClickedItem);
        rows.KeyDown += async (_, args) =>
        {
            if (args.Key != Windows.System.VirtualKey.Enter || rows.SelectedItem is not { } selected)
                return;

            args.Handled = true;
            await Choose(selected);
        };
        search.Click += async (_, _) => await update(async () =>
        {
            if (workspace)
                ViewModel.WorkspaceSearch = query.Text;
            else
                ViewModel.BoardSearch = query.Text;
            await refresh.ExecuteAsync(null);
        });
        earlier.Click += async (_, _) => await update(() => previous.ExecuteAsync(null));
        more.Click += async (_, _) => await update(() => next.ExecuteAsync(null));
        IncrementalScroll.SetCommand(rows, next);
        IncrementalScroll.SetPreviousCommand(rows, previous);
        flyout.Opened += (_, _) =>
        {
            open = true;
            viewport.Loaded();
            UpdateState();
        };
        flyout.Closed += (_, _) =>
        {
            open = false;
            viewport.Unloaded();
        };
        rows.Loaded += (_, _) =>
        {
            if (open)
                viewport.Loaded();
        };
        rows.Unloaded += (_, _) => viewport.Unloaded();
        PropertyChangedEventHandler changed = (_, _) => UpdateState();
        EventHandler windowChanged = (_, _) =>
        {
            var generation = Generation();
            viewport.WindowChanged(() => Current(generation));
            UpdateState();
        };
        PropertyChangedEventHandler selectionChanged = (_, args) =>
        {
            if (args.PropertyName is nameof(ViewModel.DefaultWorkspace) or nameof(ViewModel.DefaultBoard))
                UpdateState();
        };
        state.PropertyChanged += changed;
        ViewModel.PropertyChanged += selectionChanged;

        if (workspace)
            ViewModel.DestinationWorkspaceWindowChanged += windowChanged;
        else
            ViewModel.DestinationBoardWindowChanged += windowChanged;
        UpdateState();
        return new(button, UpdateState, () =>
        {
            closed = true;
            open = false;
            viewport.Unloaded();
            IncrementalScroll.SetCommand(rows, null);
            IncrementalScroll.SetPreviousCommand(rows, null);
            state.PropertyChanged -= changed;
            ViewModel.PropertyChanged -= selectionChanged;

            if (workspace)
                ViewModel.DestinationWorkspaceWindowChanged -= windowChanged;
            else
                ViewModel.DestinationBoardWindowChanged -= windowChanged;
        });
    }
}
