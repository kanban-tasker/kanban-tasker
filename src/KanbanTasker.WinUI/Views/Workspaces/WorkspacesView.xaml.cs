using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Views.Dialogs;
using KanbanTasker.WinUI.Services.CloudUpgrade;
using KanbanTasker.WinUI.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace KanbanTasker.WinUI.Views;

public sealed partial class WorkspacesView : Page
{
    private readonly INavigationService _navigationService;
    private readonly IWorkspaceDataModeService _dataModeService;
    private readonly KanbanApiClient _apiClient;
    private readonly LocalWorkspaceExportService _localWorkspaceExportService;

    public WorkspacesView()
    {
        InitializeComponent();
        DataContext = App.Current.ServiceHost.Services.GetRequiredService<WorkspacesViewModel>();
        _navigationService = App.Current.ServiceHost.Services.GetRequiredService<INavigationService>();
        _dataModeService = App.Current.ServiceHost.Services.GetRequiredService<IWorkspaceDataModeService>();
        _apiClient = App.Current.ServiceHost.Services.GetRequiredService<KanbanApiClient>();
        _localWorkspaceExportService = App.Current.ServiceHost.Services.GetRequiredService<LocalWorkspaceExportService>();
    }

    private WorkspacesViewModel ViewModel => (WorkspacesViewModel)DataContext;
    private DiscoveryViewportBookmark? _workspaceBookmark;
    private long _workspaceUserGeneration;
    private long _workspaceRestoreGeneration;
    private long _workspaceObservedResetGeneration;
    private bool _workspaceRestorePending;
    private double _workspaceCardWidth = 320;

    private async void WorkspacesView_Loaded(object sender, RoutedEventArgs e)
    {
        ViewModel.WorkspaceWindowChanged -= WorkspaceWindowChanged;
        ViewModel.WorkspaceWindowChanged += WorkspaceWindowChanged;
        ViewModel.WorkspaceWindowChanging -= WorkspaceWindowChanging;
        ViewModel.WorkspaceWindowChanging += WorkspaceWindowChanging;
        IncrementalScroll.SetUserIntentObserver(WorkspaceScroll, () =>
        {
            _workspaceUserGeneration++;
            _workspaceRestorePending = false;
            CaptureWorkspaceViewport();
        });
        await ViewModel.InitializeAsync();
    }

    public Task RefreshCatalogAsync() => ViewModel.ReloadAsync();

    private void WorkspacesView_Unloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.WorkspaceWindowChanged -= WorkspaceWindowChanged;
        ViewModel.WorkspaceWindowChanging -= WorkspaceWindowChanging;
        _workspaceRestoreGeneration++;
        ViewModel.Dispose();
    }

    private void WorkspaceWindowChanged(object? sender, EventArgs args)
    {
        if (ViewModel.VisibleWorkspaces.Count == 0) { _workspaceRestorePending = false; return; }
        var bookmark = _workspaceBookmark;
        var target = ViewModel.VisibleWorkspaces.FirstOrDefault(item => item.Id == bookmark?.Id)
            ?? ViewModel.VisibleWorkspaces[0];
        var top = target.Id == bookmark?.Id ? bookmark.Top : 0;
        var publication = ++_workspaceRestoreGeneration;
        var intent = _workspaceUserGeneration;
        DiscoveryListViewport.Restore(WorkspaceCards, WorkspaceScroll, ViewModel.VisibleWorkspaces.IndexOf(target), target, top,
            () => publication == _workspaceRestoreGeneration && intent == _workspaceUserGeneration
                && ViewModel.VisibleWorkspaces.Contains(target),
            () => { if (publication == _workspaceRestoreGeneration) _workspaceRestorePending = false; });
    }

    private void WorkspaceWindowChanging(object? sender, EventArgs args)
    {
        if (_workspaceObservedResetGeneration != ViewModel.WorkspaceWindowResetGeneration)
        {
            _workspaceObservedResetGeneration = ViewModel.WorkspaceWindowResetGeneration;
            _workspaceBookmark = null;
        }
        else CaptureWorkspaceViewport();
        _workspaceRestorePending = true;
    }

    private void CaptureWorkspaceViewport()
    {
        _workspaceBookmark = DiscoveryListViewport.Capture<WorkspaceItemViewModel>(WorkspaceCards, WorkspaceScroll, item => item.Id);
        ViewModel.RememberVisibleWorkspace(_workspaceBookmark?.Id);
    }

    private void WorkspaceScroll_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_workspaceRestorePending || sender is not ScrollViewer) return;
        CaptureWorkspaceViewport();
    }

    private void WorkspacesView_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        var inset = PageContentSpacing.GetHorizontalInset(width);
        var bottom = width >= 900 ? 36 : width >= 600 ? 32 : 28;
        ContentRoot.Margin = new Thickness(inset, 8, inset, bottom);

        var contentWidth = Math.Max(0,
            width - ContentRoot.Margin.Left - ContentRoot.Margin.Right);
        UpdateWorkspaceCardWidth(contentWidth);

        var stacked = contentWidth < 800;
        Grid.SetColumnSpan(HeaderTextPanel, stacked ? 2 : 1);
        Grid.SetColumnSpan(NewWorkspaceButton, stacked ? 2 : 1);
        Grid.SetColumnSpan(WorkspaceSearchBox, stacked ? 2 : 1);
        Grid.SetColumnSpan(TabButtonsPanel, stacked ? 2 : 1);
        Grid.SetColumn(NewWorkspaceButton, stacked ? 0 : 1);
        Grid.SetRow(NewWorkspaceButton, stacked ? 1 : 0);
        NewWorkspaceButton.HorizontalAlignment = stacked ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        WorkspaceFiltersGrid.HorizontalAlignment = stacked ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        WorkspaceSearchColumn.Width = stacked ? new GridLength(1, GridUnitType.Star) : new GridLength(420);
        WorkspaceSearchBox.MaxWidth = stacked ? double.PositiveInfinity : 420;
        Grid.SetColumn(TabButtonsPanel, stacked ? 0 : 1);
        Grid.SetRow(TabButtonsPanel, stacked ? 1 : 0);
    }

    private void WorkspaceCards_ElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is FrameworkElement card)
        {
            card.Width = _workspaceCardWidth;
        }
    }

    private void UpdateWorkspaceCardWidth(double contentWidth)
    {
        var cardWidth = WorkspaceCardLayout.GetCardWidth(contentWidth);
        if (_workspaceCardWidth == cardWidth)
        {
            return;
        }

        _workspaceCardWidth = cardWidth;

        for (var index = 0; index < ViewModel.VisibleWorkspaces.Count; index++)
        {
            if (WorkspaceCards.TryGetElement(index) is FrameworkElement card)
            {
                card.Width = cardWidth;
            }
        }
    }

    private async void NewWorkspaceButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new WorkspaceEditorDialog(XamlRoot);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(dialog.WorkspaceName))
        {
            return;
        }

        var created = await ViewModel.CreateAsync(dialog.WorkspaceName, dialog.WorkspaceDescription);
        if (created is null && ViewModel.LastOperationErrorCode == "max_workspaces")
        {
            await ShowWorkspaceLimitDialogAsync();
        }
    }

    private async void EditWorkspaceButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not WorkspaceItemViewModel item || !item.CanEdit)
        {
            return;
        }

        var dialog = new WorkspaceEditorDialog(XamlRoot, item.Workspace);
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(dialog.WorkspaceName))
        {
            await ViewModel.UpdateAsync(item.Id, dialog.WorkspaceName, dialog.WorkspaceDescription);
        }
    }

    private async void ArchiveWorkspaceMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not WorkspaceItemViewModel item || !item.IsOwner || item.IsArchived || !ViewModel.CanArchive)
        {
            return;
        }

        var currentNote = item.IsCurrent ? " Another active workspace will become current." : string.Empty;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Archive workspace?",
            Content = $"Archive \"{item.Name}\"? Its data is retained and it can be restored from the Archived tab. " +
                      $"It will leave active workspace selectors, stored attachments will continue counting toward storage, " +
                      $"and scheduled reminders will be suspended.{currentNote}",
            PrimaryButtonText = "Archive",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.ArchiveAsync(item.Id);
        }
    }

    private async void RestoreWorkspaceButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not WorkspaceItemViewModel item || !item.CanRestore)
        {
            return;
        }

        var restored = await ViewModel.RestoreAsync(item.Id);
        if (restored is null && ViewModel.LastOperationErrorCode == "max_workspaces")
        {
            await ShowWorkspaceLimitDialogAsync();
        }
    }

    private async void ExportWorkspaceMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is WorkspaceItemViewModel { IsOwner: true } item)
        {
            await ExportWorkspaceAsync(item);
        }
    }

    private async void DeleteWorkspaceMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not WorkspaceItemViewModel item || !item.IsOwner || !item.IsArchived)
        {
            return;
        }

        var impact = await ViewModel.GetDeletionImpactAsync(item.Id);
        if (impact is null)
        {
            await ShowMessageAsync("Deletion details unavailable", ViewModel.StatusText);
            return;
        }

        var confirmation = string.Empty;
        while (true)
        {
            var nameBox = new TextBox
            {
                Header = "Workspace name",
                PlaceholderText = item.Name,
                Text = confirmation
            };
            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Error,
                Title = "This cannot be undone",
                Message = "Boards, tasks, lists, files, AI history, reminders, and all other workspace content will be removed."
            });
            content.Children.Add(new TextBlock
            {
                Text = BuildDeletionImpactText(impact),
                TextWrapping = TextWrapping.Wrap
            });
            content.Children.Add(new TextBlock
            {
                Text = "Your account and its records, notification delivery audit, and feedback are retained. Feedback is detached from this workspace.",
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["SecondaryTextStyle"],
                TextWrapping = TextWrapping.Wrap
            });
            content.Children.Add(nameBox);
            content.Children.Add(new TextBlock
            {
                Text = $"Type {item.Name} exactly to confirm.",
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["SecondaryTextStyle"],
                TextWrapping = TextWrapping.Wrap
            });

            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Delete workspace permanently?",
                Content = content,
                PrimaryButtonText = "Delete permanently",
                SecondaryButtonText = "Export workspace",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                IsPrimaryButtonEnabled = string.Equals(confirmation.Trim(), item.Name, StringComparison.Ordinal)
            };
            nameBox.TextChanged += (_, _) =>
            {
                confirmation = nameBox.Text;
                dialog.IsPrimaryButtonEnabled = string.Equals(nameBox.Text.Trim(), item.Name, StringComparison.Ordinal);
            };

            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Secondary)
            {
                await ExportWorkspaceAsync(item);
                continue;
            }

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            if (!await ViewModel.DeletePermanentlyAsync(item.Id))
            {
                await ShowMessageAsync("Workspace was not deleted", ViewModel.StatusText);
                continue;
            }
            return;
        }
    }

    private async Task ExportWorkspaceAsync(WorkspaceItemViewModel item)
    {
        try
        {
            if (_dataModeService.IsCloudMode)
            {
                await ExportCloudWorkspaceAsync(item);
                return;
            }

            var picker = new FileSavePicker
            {
                SuggestedFileName = SanitizeFileName(item.Name) + "-workspace"
            };
            picker.FileTypeChoices.Add("Kanban Tasker workspace", new List<string> { ".zip" });
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindow));
            var destination = await picker.PickSaveFileAsync();
            if (destination is null)
            {
                return;
            }

            await _localWorkspaceExportService.ExportWorkspacePackageAsync(item.Id, destination.Path);
            await ShowMessageAsync("Workspace exported", $"{item.Name} was saved. Extract the ZIP and open Start here.html to browse your files.");
        }
        catch (Exception exception)
        {
            await ShowMessageAsync("Workspace export failed", exception.Message);
        }
    }

    private async Task ExportCloudWorkspaceAsync(WorkspaceItemViewModel item)
    {
        WorkspaceExportJobDto? job = null;
        StorageFile? stagedPackage = null;
        using var cancellation = new CancellationTokenSource();
        var closingAfterDownload = false;
        var status = new TextBlock { Text = "Preparing the workspace package…", TextWrapping = TextWrapping.Wrap };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Export workspace",
            Content = new StackPanel
            {
                Spacing = 12,
                Children = { new ProgressRing { IsActive = true, Width = 28, Height = 28 }, status }
            },
            CloseButtonText = "Cancel"
        };
        dialog.Closing += (_, _) =>
        {
            if (!closingAfterDownload)
            {
                cancellation.Cancel();
            }
        };
        var dialogTask = dialog.ShowAsync().AsTask();
        try
        {
            job = await _apiClient.CreateWorkspaceExportAsync(item.Id, cancellation.Token);
            while (job.Status is "queued" or "processing")
            {
                var completed = await Task.WhenAny(dialogTask, Task.Delay(750, cancellation.Token));
                if (completed == dialogTask)
                {
                    await cancellation.CancelAsync();
                    await _apiClient.CancelWorkspaceExportAsync(job.Id);
                    return;
                }
                job = await _apiClient.GetWorkspaceExportAsync(job.Id, cancellation.Token);
                status.Text = job.Status == "processing" ? "Packaging workspace data and attachments…" : "Waiting to start export…";
            }

            if (!string.Equals(job.Status, "completed", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(job.ErrorMessage ?? "The workspace export could not be completed.");
            }

            status.Text = "Downloading the workspace package…";
            stagedPackage = await ApplicationData.Current.TemporaryFolder.CreateFileAsync(
                $"workspace-export-{Guid.NewGuid():N}.zip",
                CreationCollisionOption.FailIfExists);
            WorkspaceExportDownloadLinkDto link;
            await using (var stagingStream = await stagedPackage.OpenStreamForWriteAsync())
            {
                link = await _apiClient.DownloadWorkspaceExportAsync(job.Id, stagingStream, cancellation.Token);
                await stagingStream.FlushAsync(cancellation.Token);
            }

            closingAfterDownload = true;
            dialog.Hide();
            await dialogTask;

            var picker = new FileSavePicker
            {
                SuggestedFileName = GetSuggestedExportFileName(link.FileName, item.Name)
            };
            picker.FileTypeChoices.Add("Kanban Tasker workspace", new List<string> { ".zip" });
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindow));
            var destination = await picker.PickSaveFileAsync();
            if (destination is null)
            {
                return;
            }

            await stagedPackage.CopyAndReplaceAsync(destination);
            await ShowMessageAsync("Workspace exported", $"{item.Name} was saved. Extract the ZIP and open Start here.html to browse your files.");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (job is not null)
            {
                try { await _apiClient.CancelWorkspaceExportAsync(job.Id); } catch { }
            }
        }
        finally
        {
            if (!dialogTask.IsCompleted)
            {
                dialog.Hide();
            }

            try
            {
                await dialogTask;
            }
            catch
            {
                // The export error is reported by the owning workflow after the progress dialog has closed.
            }

            if (stagedPackage is not null)
            {
                try
                {
                    await stagedPackage.DeleteAsync(StorageDeleteOption.PermanentDelete);
                }
                catch
                {
                    // Temporary export cleanup is best effort; the app temp directory remains the ownership boundary.
                }
            }
        }
    }

    private static string GetSuggestedExportFileName(string? serverFileName, string workspaceName)
    {
        var name = Path.GetFileNameWithoutExtension(serverFileName);
        if (string.IsNullOrWhiteSpace(name))
        {
            name = SanitizeFileName(workspaceName) + "-workspace";
        }

        return SanitizeFileName(name);
    }

    private async Task ShowMessageAsync(string title, string? message)
    {
        await new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = string.IsNullOrWhiteSpace(message) ? "Try again." : message,
            CloseButtonText = "Close"
        }.ShowAsync();
    }

    private static string BuildDeletionImpactText(WorkspaceDeletionImpactDto impact) =>
        $"{impact.MemberCount} members · {impact.BoardCount} boards · {impact.TaskCount} tasks · " +
        $"{impact.ListCount} lists · {impact.ListItemCount} list items · {impact.AttachmentCount} attachments " +
        $"({FormatBytes(impact.AttachmentBytes)}) · {impact.AiConversationCount} AI conversations · {impact.ReminderCount} reminders";

    private static string FormatBytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024d:F1} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1024d / 1024:F1} MB",
        _ => $"{bytes / 1024d / 1024 / 1024:F1} GB"
    };

    private static string SanitizeFileName(string name)
    {
        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '-');
        }
        return string.IsNullOrWhiteSpace(name) ? "workspace" : name.Trim();
    }

    private async void MakeCurrentButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is WorkspaceItemViewModel { CanMakeCurrent: true } item)
        {
            await ViewModel.MakeCurrentAsync(item);
        }
    }

    private async void ManageWorkspaceTagsButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not WorkspaceItemViewModel { IsArchived: false } item)
        {
            return;
        }

        if (!item.IsCurrent)
        {
            await ViewModel.MakeCurrentAsync(item);
            if (!item.IsCurrent)
            {
                return;
            }
        }

        _navigationService.NavigateTo(
            NavigationPageKeys.WorkspaceTagsPage,
            new WorkspaceTagsNavigationRequest(
                item.Workspace.Id,
                item.Workspace.Name,
                NavigationPageKeys.WorkspacesPage));
    }

    private void ActiveTabButton_Click(object sender, RoutedEventArgs e) => ViewModel.ShowArchived = false;

    private void ArchivedTabButton_Click(object sender, RoutedEventArgs e) => ViewModel.ShowArchived = true;

    private async void RetryButton_Click(object sender, RoutedEventArgs e) => await ViewModel.ReloadAsync();

    private async Task ShowWorkspaceLimitDialogAsync()
    {
        if (await PlanLimitDialog.ShowAsync(XamlRoot, "Workspace limit reached", ViewModel.StatusText))
        {
            _navigationService.NavigateTo(NavigationPageKeys.AccountPlanPage, AccountPlanSection.Plan);
        }
    }
}
