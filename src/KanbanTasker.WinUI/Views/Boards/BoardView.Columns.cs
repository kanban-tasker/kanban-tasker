using System;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Controls;
using KanbanTasker.WinUI.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace KanbanTasker.WinUI.Views;

public sealed partial class BoardView
{
    private bool _isAddingColumn;

    private async Task ShowColumnDialogSafelyAsync(Func<Task> show)
    {
        var owner = ViewModel;
        try
        {
            await show();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            App.Current.ServiceHost.Services.GetService<ILoggerService>()?.Warn(
                $"Column dialog could not open. Category={exception.GetType().Name}");

            if (!ReferenceEquals(owner, ViewModel) || !IsLoaded)
                return;

            await new ContentDialog
            {
                Title = "Columns could not load",
                Content = "Please try opening Columns again. If this continues, refresh the board and try again.",
                CloseButtonText = "Close",
                XamlRoot = XamlRoot
            }.ShowAsync();
        }
    }

    private async Task ShowPagedColumnOrderAsync()
    {
        var owner = ViewModel;
        using var editor = owner.CreateColumnOrderEditSession();
        await editor.LoadMoreAsync();

        var list = new ListView
        {
            ItemsSource = editor.Columns,
            DisplayMemberPath = nameof(BoardColumnSummaryDto.Name),
            SelectionMode = ListViewSelectionMode.Single,
            MinHeight = 260,
            MaxHeight = 360
        };
        AutomationProperties.SetName(list, "Columns to reorder");

        var status = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };
        AutomationProperties.SetLiveSetting(status, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);

        var up = new Button
        {
            Content = "Move up"
        };

        var down = new Button
        {
            Content = "Move down"
        };

        var panel = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                list,
                status,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children = { up, down }
                }
            }
        };

        var dialog = new ContentDialog
        {
            Title = "Manage columns",
            Content = panel,
            PrimaryButtonText = "Save order",
            CloseButtonText = "Cancel",
            XamlRoot = XamlRoot,
            DefaultButton = ContentDialogButton.Primary
        };

        var busy = false;
        var saving = false;
        var closed = false;
        var actionError = string.Empty;

        bool IsCurrent() => !closed && ReferenceEquals(owner, ViewModel) && IsLoaded;

        var viewport = new ReversibleListViewport(
            list,
            row => (row as BoardColumnSummaryDto)?.Id,
            () => editor.VisibleColumnId,
            editor.CaptureViewport,
            IsCurrent);

        var more = new AsyncRelayCommand(
            () => BrowseAsync(editor.LoadMoreAsync),
            () => IsCurrent() && !busy && editor.CanLoadMore);

        var previous = new AsyncRelayCommand(
            () => BrowseAsync(editor.LoadPreviousAsync),
            () => IsCurrent() && !busy && editor.CanLoadPrevious);
        IncrementalScroll.SetCommand(list, more);
        IncrementalScroll.SetPreviousCommand(list, previous);
        list.Loaded += (_, _) => viewport.Loaded();
        list.Unloaded += (_, _) => viewport.Unloaded();

        void Update()
        {
            status.Text = busy
                ? saving ? "Saving column order…" : "Loading columns…"
                : !string.IsNullOrEmpty(actionError)
                    ? actionError
                    : string.IsNullOrEmpty(editor.Error) ? editor.StatusMessage : editor.Error;

            if (!busy && editor.Pages.HasError)
            {
                status.Text += " Close and reopen Manage columns to try again.";
            }

            status.Visibility = string.IsNullOrEmpty(status.Text) ? Visibility.Collapsed : Visibility.Visible;
            IncrementalScroll.SetHasError(list, editor.Pages.HasError || !string.IsNullOrEmpty(editor.Error));
            up.IsEnabled = down.IsEnabled = !busy && editor.CanSave && editor.SelectedColumn is not null;
            dialog.IsPrimaryButtonEnabled = !busy && editor.CanSave && editor.HasChanges;
        }

        async Task MoveAsync(int direction)
        {
            if (busy || editor.SelectedColumn is not { } selected)
            {
                return;
            }

            busy = true;
            actionError = string.Empty;
            Update();
            try
            {
                await editor.MoveAsync(selected.Id, direction);

                if (!IsCurrent())
                {
                    return;
                }

                list.SelectedItem = editor.SelectedColumn;
                list.ScrollIntoView(selected);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception)
            {
                actionError = "The column could not move. Close this dialog and try again.";
            }
            finally
            {
                busy = false;

                if (IsCurrent())
                {
                    Update();
                }
            }
        }

        up.Click += async (_, _) => await MoveAsync(-1);
        down.Click += async (_, _) => await MoveAsync(1);

        async Task BrowseAsync(Func<Task> read)
        {
            if (busy || !IsCurrent())
            {
                return;
            }

            busy = true;
            actionError = string.Empty;
            Update();
            try
            {
                await read();

                if (!IsCurrent())
                {
                    return;
                }

                list.SelectedItem = editor.SelectedColumn;
                viewport.WindowChanged(IsCurrent);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception)
            {
                actionError = "Columns could not load. Close this dialog and try again.";
            }
            finally
            {
                busy = false;

                if (IsCurrent())
                {
                    Update();
                }
            }
        }

        list.SelectionChanged += (_, _) =>
        {
            if (!busy && list.SelectedItem is BoardColumnSummaryDto selected)
            {
                editor.SelectColumn(selected);
            }

            Update();
        };
        dialog.Closed += (_, _) => closed = true;
        dialog.CloseButtonClick += (_, args) => args.Cancel = saving;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;

            if (busy || !IsCurrent() || !editor.CanSave || !editor.HasChanges)
            {
                return;
            }

            var deferral = args.GetDeferral();
            saving = true;
            busy = true;
            Update();
            try
            {
                args.Cancel = !await owner.SaveColumnOrderAsync(editor);

                if (args.Cancel)
                {
                    actionError = owner.LoadErrorMessage;
                }
            }
            finally
            {
                saving = false;
                busy = false;

                if (IsCurrent())
                {
                    Update();
                }

                deferral.Complete();
            }
        };
        Update();
        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            closed = true;
            viewport.Unloaded();
            IncrementalScroll.SetCommand(list, null);
            IncrementalScroll.SetPreviousCommand(list, null);
            list.ItemsSource = null;
        }
    }

    private async Task ShowPagedColumnEditAsync(bool delete, int? columnId = null)
    {
        var owner = ViewModel;
        using var editor = owner.CreateColumnOrderEditSession();
        await editor.LoadAroundAsync(columnId);

        var initial = columnId is int requested
            ? editor.Columns.FirstOrDefault(column => column.Id == requested)
            : editor.Columns.FirstOrDefault();

        if (initial is not null)
        {
            editor.SelectColumn(initial);
        }

        var status = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };

        var name = new TextBox
        {
            Header = "Column name",
            MaxLength = 120
        };

        var maximum = new NumberBox
        {
            Header = "Maximum tasks",
            Minimum = 1,
            Maximum = 1000,
            Value = 10,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
        };

        var unlimited = new ToggleSwitch
        {
            Header = "Task limit",
            OnContent = "No max",
            OffContent = "Limit column"
        };

        var busy = false;
        var saving = false;
        var closed = false;
        var actionError = columnId.HasValue && initial is null && !editor.Pages.HasError
            ? "This column is no longer available. Close this dialog and refresh the board."
            : editor.Pages.IsComplete && initial is null ? "This board has no columns to edit." : string.Empty;
        using var picker = new ColumnEditPicker(editor);
        var panel = new StackPanel
        {
            Spacing = 12,
            Children = { picker, status }
        };

        if (delete)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "Deletes this column and all of its tasks, including archived tasks.",
                TextWrapping = TextWrapping.Wrap
            });
        }
        else
        {
            panel.Children.Add(name);
            panel.Children.Add(unlimited);
            panel.Children.Add(maximum);
        }

        var dialog = new ContentDialog
        {
            Title = delete ? "Delete column?" : "Edit column",
            Content = panel,
            PrimaryButtonText = delete ? "Delete column and tasks" : "Save",
            CloseButtonText = "Cancel",
            XamlRoot = XamlRoot,
            DefaultButton = delete ? ContentDialogButton.Close : ContentDialogButton.Primary
        };
        int? draftColumnId = null;

        void Update()
        {
            picker.Refresh(!busy);
            dialog.IsPrimaryButtonEnabled = !busy && editor.CanSave && editor.SelectedColumn is not null;

            var error = string.IsNullOrEmpty(actionError) ? editor.Error : actionError;
            status.Text = busy ? saving ? "Saving column…" : "Loading columns…" : error;

            if (!busy && editor.Pages.HasError)
            {
                status.Text += " Close and reopen the column list to try again.";
            }

            status.Visibility = string.IsNullOrEmpty(status.Text) ? Visibility.Collapsed : Visibility.Visible;
        }

        void Select()
        {
            if (busy)
            {
                return;
            }

            if (picker.SelectedColumn is not BoardColumnSummaryDto column)
            {
                return;
            }

            Update();

            if (draftColumnId == column.Id)
            {
                return;
            }

            draftColumnId = column.Id;
            name.Text = column.Name;
            unlimited.IsOn = column.MaxTaskLimit <= 0;
            maximum.Value = column.MaxTaskLimit <= 0 ? 10 : column.MaxTaskLimit;
            maximum.IsEnabled = !unlimited.IsOn;
        }

        unlimited.Toggled += (_, _) => maximum.IsEnabled = !unlimited.IsOn;
        picker.SelectionChanged += (_, _) => Select();
        picker.ReadColumnsAsync = BrowseAsync;

        async Task BrowseAsync(Func<Task> read)
        {
            if (busy || closed)
            {
                return;
            }

            busy = true;
            Update();
            try
            {
                await read();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception)
            {
                actionError = "Columns could not load. Close this dialog and try again.";
            }
            finally
            {
                busy = false;

                if (!closed)
                {
                    Update();
                }
            }
        }

        dialog.Closed += (_, _) => closed = true;
        dialog.CloseButtonClick += (_, args) => args.Cancel = saving;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;

            if (editor.SelectedColumn is not { } selected)
            {
                return;
            }

            var deferral = args.GetDeferral();
            saving = true;
            busy = true;
            Update();
            try
            {
                var revision = editor.RequireRevision();
                var limit = unlimited.IsOn
                    ? 0
                    : Math.Clamp(double.IsFinite(maximum.Value) ? (int)Math.Round(maximum.Value) : 10, 1, 1000);

                var saved = delete
                    ? await owner.DeletePagedColumnAsync(selected, revision)
                    : await owner.SavePagedColumnAsync(selected, name.Text, limit, revision);
                args.Cancel = !saved;

                if (!saved)
                {
                    actionError = owner.LoadErrorMessage;
                }
            }
            catch (Exception exception)
            {
                actionError = exception.Message;
            }
            finally
            {
                saving = false;
                busy = false;
                Update();
                deferral.Complete();
            }
        };

        Select();
        Update();
        await dialog.ShowAsync();
    }
}
