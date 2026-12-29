using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Presentation.Models;
using CommunityToolkit.WinUI.Controls;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.WinUI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.ComponentModel;
using Windows.ApplicationModel;
using Windows.System;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace KanbanTasker.WinUI.Views
{
    public sealed partial class SettingsView : Page
    {
        private void OpenMicrosoftTodo_Click(object sender, RoutedEventArgs e) =>
            App.Current.ServiceHost.Services.GetRequiredService<KanbanTasker.Shared.Services.INavigationService>()
                .NavigateTo(KanbanTasker.Shared.Enums.NavigationPageKeys.MicrosoftTodoPage);

        private void OpenAccountPlan_Click(object sender, RoutedEventArgs e) =>
            App.Current.ServiceHost.Services.GetRequiredService<KanbanTasker.Shared.Services.INavigationService>()
                .NavigateTo(KanbanTasker.Shared.Enums.NavigationPageKeys.AccountPlanPage,
                    KanbanTasker.Shared.Enums.AccountPlanSection.Account);
        private bool _isLocalAiStateSubscribed;
        private async void WhatsNewButton_Click(object sender, RoutedEventArgs e)
        {
            WhatsNewButton.IsEnabled = false;
            try
            {
                await App.Current.ServiceHost.Services.GetRequiredService<Services.LaunchExperience.ReleaseNotesDialogService>()
                    .ShowAsync(XamlRoot, automatically: false);
            }
            finally
            {
                WhatsNewButton.IsEnabled = true;
            }
        }

        private async void WelcomeGuideButton_Click(object sender, RoutedEventArgs e)
        {
            WelcomeGuideButton.IsEnabled = false;
            try
            {
                await new FirstRunDialog { XamlRoot = XamlRoot }.ShowAsync();
            }
            finally
            {
                WelcomeGuideButton.IsEnabled = true;
            }
        }

        private SettingsLayoutMode? _layoutMode;
        public SettingsView()
        {
            InitializeComponent();
            AppVersionText.Text = GetAppVersionText();
            var clientEnvironment = App.Current.ServiceHost.Services.GetRequiredService<Configuration.ClientEnvironmentOptions>();
            if (clientEnvironment.ShowEnvironmentBadge)
            {
                AboutEnvironmentBadgeText.Text = clientEnvironment.Name;
                AboutEnvironmentBadge.Visibility = Visibility.Visible;
            }
            DataContext = App.Current.ServiceHost.Services.GetRequiredService<SettingsViewModel>();
            Loaded += SettingsView_Loaded;
            Unloaded += SettingsView_Unloaded;
            SizeChanged += SettingsView_SizeChanged;
        }

        private SettingsViewModel ViewModel => (SettingsViewModel)DataContext;

        private void DueNotificationsToggle_Toggled(object sender, RoutedEventArgs e)
        {
            DispatcherQueue.TryEnqueueObserved(() =>
                App.Current.ServiceHost.Services
                    .GetRequiredService<TaskReminderService>()
                    .SynchronizeScheduledNotifications());
        }

        private void SettingsView_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            ApplyResponsiveLayout(GetLayoutMode(ActualWidth));
        }

        private static SettingsLayoutMode GetLayoutMode(double width)
        {
            return width < 480
                ? SettingsLayoutMode.Narrow
                : width < 760
                    ? SettingsLayoutMode.Compact
                    : SettingsLayoutMode.Wide;
        }

        private static Thickness GetContentMargin(SettingsLayoutMode mode)
        {
            return mode switch
            {
                SettingsLayoutMode.Wide => new Thickness(24, 8, 24, 32),
                SettingsLayoutMode.Compact => new Thickness(20, 8, 20, 28),
                SettingsLayoutMode.Narrow => new Thickness(16, 8, 16, 24),
                _ => new Thickness(16, 8, 16, 16)
            };
        }

        private static void ConfigureActionPanel(Panel panel, bool stackActions)
        {
            if (panel is StackPanel stackPanel)
            {
                stackPanel.Orientation = stackActions ? Orientation.Vertical : Orientation.Horizontal;
            }

            panel.HorizontalAlignment = stackActions ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
            foreach (var child in panel.Children)
            {
                if (child is FrameworkElement element)
                {
                    element.HorizontalAlignment = stackActions && panel is StackPanel
                        ? HorizontalAlignment.Stretch
                        : HorizontalAlignment.Left;
                }
            }
        }

        private static void ConfigureSequentialGrid(Grid grid, int columnCount)
        {
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();

            for (var column = 0; column < columnCount; column++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }

            var rowCount = Math.Max(1, (int)Math.Ceiling(grid.Children.Count / (double)columnCount));
            for (var row = 0; row < rowCount; row++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }

            for (var index = 0; index < grid.Children.Count; index++)
            {
                if (grid.Children[index] is not FrameworkElement child)
                {
                    continue;
                }

                Grid.SetColumn(child, index % columnCount);
                Grid.SetRow(child, index / columnCount);
                Grid.SetColumnSpan(child, 1);
                Grid.SetRowSpan(child, 1);
            }
        }

        private void ConfigureAboutLayout(bool stackContent)
        {
            AboutGrid.ColumnDefinitions.Clear();
            AboutGrid.RowDefinitions.Clear();
            AboutGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AboutGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            AboutGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Grid.SetColumn(AboutLogo, 0);
            Grid.SetRow(AboutLogo, 0);
            Grid.SetColumn(AboutIdentity, 1);
            Grid.SetRow(AboutIdentity, 0);
            Grid.SetColumnSpan(AboutMetadata, 1);

            if (stackContent)
            {
                AboutGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(AboutMetadata, 0);
                Grid.SetRow(AboutMetadata, 1);
                Grid.SetColumnSpan(AboutMetadata, 2);
                AboutMetadata.HorizontalAlignment = HorizontalAlignment.Left;
                AboutMetadata.VerticalAlignment = VerticalAlignment.Top;
                AppVersionText.HorizontalAlignment = HorizontalAlignment.Left;
                CopyrightText.HorizontalAlignment = HorizontalAlignment.Left;
                return;
            }

            AboutGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(AboutMetadata, 2);
            Grid.SetRow(AboutMetadata, 0);
            AboutMetadata.HorizontalAlignment = HorizontalAlignment.Right;
            AboutMetadata.VerticalAlignment = VerticalAlignment.Center;
            AppVersionText.HorizontalAlignment = HorizontalAlignment.Right;
            CopyrightText.HorizontalAlignment = HorizontalAlignment.Right;
        }

        private void ConfigureUpdatesLayout(bool stackContent)
        {
            UpdatesGrid.ColumnDefinitions.Clear();
            UpdatesGrid.RowDefinitions.Clear();
            UpdatesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            UpdatesGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(UpdatesDescription, 0);
            Grid.SetRow(UpdatesDescription, 0);

            if (stackContent)
            {
                UpdatesGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(UpdatesActions, 0);
                Grid.SetRow(UpdatesActions, 1);
                ConfigureActionPanel(UpdatesActions, true);
                return;
            }

            UpdatesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(UpdatesActions, 1);
            Grid.SetRow(UpdatesActions, 0);
            ConfigureActionPanel(UpdatesActions, false);
            UpdatesActions.HorizontalAlignment = HorizontalAlignment.Right;
        }

        private static string GetAppVersionText()
        {
            try
            {
                var version = Package.Current.Id.Version;
                return $"Version {version.Major}.{version.Minor}.{version.Build}.{version.Revision}";
            }
            catch
            {
                var version = typeof(SettingsView).Assembly.GetName().Version;
                return version == null ? "Version unavailable" : $"Version {version}";
            }
        }

        private async void SettingsView_Loaded(object sender, RoutedEventArgs e)
        {
            SubscribeToLocalAiState();
            UpdateResponsiveLayout();
            await ViewModel.InitializeAsync();
            UpdateResponsiveLayout();
        }

        private void UpdateResponsiveLayout()
        {
            ApplyResponsiveLayout(GetLayoutMode(ActualWidth));
        }

        private enum SettingsLayoutMode
        {
            Wide,
            Compact,
            Narrow
        }

        private void SettingsView_Unloaded(object sender, RoutedEventArgs e)
        {
            LocalOpenAiKeyBox.Password = string.Empty;
            if (_isLocalAiStateSubscribed)
            {
                ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
                _isLocalAiStateSubscribed = false;
            }

        }

        private async void BackupNowButton_Click(object sender, RoutedEventArgs e)
        {
            using var cancellation = new CancellationTokenSource();
            var isBackingUp = false;
            var estimatedBackupSize = await EstimateLocalWorkspaceBackupSizeAsync();
            var progress = new ProgressRing
            {
                IsIndeterminate = true,
                Visibility = Visibility.Collapsed,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Width = 28,
                Height = 28
            };
            var messageText = new TextBlock
            {
                Text = estimatedBackupSize is null
                    ? "This will upload a new Kanban Tasker backup package and replace the existing cloud backup. Attachments are included."
                    : $"This will upload about {FormatBytes(estimatedBackupSize.Value)} of local workspace data, including attachments, and replace the existing cloud backup.",
                TextWrapping = TextWrapping.WrapWholeWords
            };
            var statusText = new TextBlock
            {
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["SecondaryTextStyle"],
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.WrapWholeWords,
                MaxWidth = 440,
                Visibility = Visibility.Collapsed
            };
            var statusRow = new Grid
            {
                ColumnSpacing = 10,
                Visibility = Visibility.Collapsed,
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = GridLength.Auto },
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = GridLength.Auto }
                }
            };
            var cancelBackupButton = new Button
            {
                Content = "Cancel backup",
                Visibility = Visibility.Collapsed,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(progress, 0);
            Grid.SetColumn(statusText, 1);
            Grid.SetColumn(cancelBackupButton, 2);
            statusRow.Children.Add(progress);
            statusRow.Children.Add(statusText);
            statusRow.Children.Add(cancelBackupButton);
            var content = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    messageText,
                    statusRow
                }
            };

            var dialog = new ContentDialog
            {
                Title = "Back up to OneDrive?",
                Content = content,
                PrimaryButtonText = "Back up",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot
            };

            dialog.PrimaryButtonClick += async (_, args) =>
            {
                args.Cancel = true;
                if (isBackingUp || !ViewModel.BackupOneDriveCommand.CanExecute(null))
                {
                    return;
                }

                var deferral = args.GetDeferral();
                try
                {
                    isBackingUp = true;
                    dialog.IsPrimaryButtonEnabled = false;
                    dialog.CloseButtonText = string.Empty;
                    dialog.PrimaryButtonText = "Backing up...";
                    statusRow.Visibility = Visibility.Visible;
                    progress.Visibility = Visibility.Visible;
                    progress.IsActive = true;
                    cancelBackupButton.Visibility = Visibility.Visible;
                    cancelBackupButton.IsEnabled = true;
                    statusText.Text = "Creating OneDrive backup...";
                    statusText.Visibility = Visibility.Visible;

                    var backupProgress = new Progress<string>(message => statusText.Text = message);
                    await Task.Yield();
                    await ViewModel.BackupOneDriveAsync(cancellation.Token, backupProgress);

                    progress.IsActive = false;
                    progress.Visibility = Visibility.Collapsed;
                    cancelBackupButton.Visibility = Visibility.Collapsed;
                    dialog.PrimaryButtonText = string.Empty;
                    dialog.CloseButtonText = "Close";

                    if (string.Equals(ViewModel.OneDriveStatus, "Backup completed", StringComparison.OrdinalIgnoreCase))
                    {
                        dialog.Title = "Backup complete";
                        messageText.Text = "Your local workspace backup is now in your OneDrive app folder.";
                        statusText.Text = ViewModel.LastBackupText;
                    }
                    else if (string.Equals(ViewModel.OneDriveStatus, "OneDrive backup was canceled.", StringComparison.OrdinalIgnoreCase))
                    {
                        dialog.Title = "Backup canceled";
                        messageText.Text = "The OneDrive backup was canceled before it completed.";
                        statusText.Text = "No backup was replaced.";
                    }
                    else
                    {
                        dialog.Title = "Backup could not complete";
                        messageText.Text = "Kanban Tasker could not finish the OneDrive backup.";
                        statusText.Text = ViewModel.OneDriveStatus;
                    }
                }
                finally
                {
                    isBackingUp = false;
                    deferral.Complete();
                }
            };

            dialog.CloseButtonClick += (_, args) =>
            {
                if (!isBackingUp)
                {
                    return;
                }

                args.Cancel = true;
                if (!cancellation.IsCancellationRequested)
                {
                    cancellation.Cancel();
                    dialog.CloseButtonText = "Canceling...";
                    statusText.Text = "Canceling backup...";
                }
            };

            cancelBackupButton.Click += (_, _) =>
            {
                if (!isBackingUp || cancellation.IsCancellationRequested)
                {
                    return;
                }

                cancellation.Cancel();
                cancelBackupButton.IsEnabled = false;
                cancelBackupButton.Content = "Canceling...";
                statusText.Text = "Canceling backup...";
            };

            await dialog.ShowAsync();
        }

        private void SubscribeToLocalAiState()
        {
            if (_isLocalAiStateSubscribed)
            {
                return;
            }

            ViewModel.PropertyChanged += ViewModel_PropertyChanged;
            _isLocalAiStateSubscribed = true;
        }

        private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(SettingsViewModel.ShowLocalAiSettings) || ViewModel.ShowLocalAiSettings)
            {
                return;
            }

            if (DispatcherQueue.HasThreadAccess)
            {
                LocalOpenAiKeyBox.Password = string.Empty;
                return;
            }

            DispatcherQueue.TryEnqueueObserved(() => LocalOpenAiKeyBox.Password = string.Empty);
        }

        private static Task<long?> EstimateLocalWorkspaceBackupSizeAsync()
        {
            return Task.Run<long?>(() =>
            {
                try
                {
                    var root = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "KanbanTaskerCommunity");
                    if (!Directory.Exists(root))
                    {
                        return 0;
                    }

                    return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                        .Select(path =>
                        {
                            try
                            {
                                return new FileInfo(path).Length;
                            }
                            catch
                            {
                                return 0L;
                            }
                        })
                        .Sum();
                }
                catch
                {
                    return null;
                }
            });
        }

        private static string FormatBytes(long bytes)
        {
            string[] units = ["bytes", "KB", "MB", "GB"];
            var size = (double)bytes;
            var unit = 0;
            while (size >= 1024 && unit < units.Length - 1)
            {
                size /= 1024;
                unit++;
            }

            return unit == 0 ? $"{bytes} {units[unit]}" : $"{size:0.#} {units[unit]}";
        }

        private async void RestoreButton_Click(object sender, RoutedEventArgs e)
        {
            using var cancellation = new CancellationTokenSource();
            var isRestoring = false;
            var restoreReady = false;

            var messageText = new TextBlock
            {
                Text = "This will download your OneDrive backup and stage it for restore. After restart, it will replace the current local workspace data on this device.",
                TextWrapping = TextWrapping.WrapWholeWords
            };
            var progress = new ProgressRing
            {
                Width = 22,
                Height = 22,
                IsActive = false,
                Visibility = Visibility.Collapsed
            };
            var statusText = new TextBlock
            {
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["SecondaryTextStyle"],
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.WrapWholeWords,
                MaxWidth = 440,
                Visibility = Visibility.Collapsed
            };
            var statusRow = new Grid
            {
                ColumnSpacing = 10,
                Visibility = Visibility.Collapsed,
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = GridLength.Auto },
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }
                }
            };
            Grid.SetColumn(progress, 0);
            Grid.SetColumn(statusText, 1);
            statusRow.Children.Add(progress);
            statusRow.Children.Add(statusText);
            var content = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    messageText,
                    statusRow
                }
            };

            var dialog = new ContentDialog
            {
                Title = "Restore OneDrive backup?",
                Content = content,
                PrimaryButtonText = "Restore",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot
            };

            dialog.PrimaryButtonClick += async (_, args) =>
            {
                args.Cancel = true;
                if (restoreReady)
                {
                    if (!TryRestartKanbanTasker())
                    {
                        dialog.Title = "Restart Kanban Tasker";
                        messageText.Text = "Close and reopen Kanban Tasker to apply the restored backup.";
                        dialog.PrimaryButtonText = string.Empty;
                        dialog.CloseButtonText = "Close";
                    }

                    return;
                }

                if (isRestoring || !ViewModel.RestoreOneDriveCommand.CanExecute(null))
                {
                    return;
                }

                var deferral = args.GetDeferral();
                try
                {
                    isRestoring = true;
                    dialog.IsPrimaryButtonEnabled = false;
                    dialog.CloseButtonText = "Cancel restore";
                    dialog.PrimaryButtonText = "Restoring...";
                    statusRow.Visibility = Visibility.Visible;
                    progress.Visibility = Visibility.Visible;
                    progress.IsActive = true;
                    statusText.Visibility = Visibility.Visible;
                    statusText.Text = "Downloading backup...";

                    var restoreProgress = new Progress<string>(message => statusText.Text = message);
                    await Task.Yield();
                    await ViewModel.RestoreOneDriveAsync(cancellation.Token, restoreProgress);

                    progress.IsActive = false;
                    progress.Visibility = Visibility.Collapsed;
                    dialog.IsPrimaryButtonEnabled = true;
                    dialog.CloseButtonText = "Close";

                    if (string.Equals(
                            ViewModel.OneDriveStatus,
                            "Restore downloaded. Restart Kanban Tasker to apply it before continuing.",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        restoreReady = true;
                        dialog.Title = "Restore ready";
                        messageText.Text = "Your OneDrive backup is staged. Restart Kanban Tasker now to apply it before continuing.\n\nRestart required.";
                        statusRow.Visibility = Visibility.Collapsed;
                        dialog.PrimaryButtonText = "Restart Kanban Tasker";
                    }
                    else if (cancellation.IsCancellationRequested ||
                        string.Equals(ViewModel.OneDriveStatus, "OneDrive restore was canceled.", StringComparison.OrdinalIgnoreCase))
                    {
                        dialog.Title = "Restore canceled";
                        messageText.Text = "The OneDrive restore was canceled before it was staged.";
                        statusText.Text = "No local data was changed.";
                        dialog.PrimaryButtonText = string.Empty;
                    }
                    else
                    {
                        dialog.Title = "Restore could not complete";
                        messageText.Text = "Kanban Tasker could not finish the OneDrive restore.";
                        statusText.Text = ViewModel.OneDriveStatus;
                        dialog.PrimaryButtonText = string.Empty;
                    }
                }
                finally
                {
                    isRestoring = false;
                    deferral.Complete();
                }
            };

            dialog.CloseButtonClick += (_, args) =>
            {
                if (!isRestoring)
                {
                    return;
                }

                args.Cancel = true;
                if (!cancellation.IsCancellationRequested)
                {
                    cancellation.Cancel();
                    dialog.CloseButtonText = "Canceling...";
                    statusText.Text = "Canceling restore...";
                }
            };

            await dialog.ShowAsync();
        }

        private static bool TryRestartKanbanTasker()
        {
            try
            {
                var restartResult = Microsoft.Windows.AppLifecycle.AppInstance.Restart(string.Empty);
                if (string.Equals(restartResult.ToString(), "RestartPending", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch
            {
                // Fall back to launching the current process when AppLifecycle restart is unavailable.
            }

            try
            {
                var processPath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(processPath))
                {
                    return false;
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = processPath,
                    UseShellExecute = true
                });
                Microsoft.UI.Xaml.Application.Current.Exit();
                return true;
            }
            catch
            {
                return false;
            }
        }

        private async void ImportLegacyDatabaseButton_Click(object sender, RoutedEventArgs e)
        {
            if (!ViewModel.IsLegacyMigrationEnabled) return;

            var picker = new FileOpenPicker();
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindow));
            picker.FileTypeFilter.Add(".db");
            picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;

            var file = await picker.PickSingleFileAsync();
            if (file == null)
            {
                return;
            }

            var confirmDialog = new ContentDialog
            {
                Title = "Import legacy Kanban Tasker database?",
                Content = "This creates safety backups, then imports boards, columns, tasks, dates, priorities, and tags into the current app. Existing new data stays in place.",
                PrimaryButtonText = "Import",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot
            };

            if (await confirmDialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }

            var result = await ViewModel.ImportLegacyDatabaseAsync(file.Path);
            var resultDialog = new ContentDialog
            {
                Title = result.Success ? "Legacy import complete" : "Legacy import failed",
                Content = string.IsNullOrWhiteSpace(result.LegacyBackupPath)
                    ? result.ToSummary()
                    : $"{result.ToSummary()}\n\nLegacy backup:\n{result.LegacyBackupPath}",
                CloseButtonText = "Close",
                XamlRoot = XamlRoot
            };
            await resultDialog.ShowAsync();
        }

        private async void SendFeedbackButton_Click(object sender, RoutedEventArgs e)
        {
            if (!ViewModel.AccountSummary.HasSignedInAccount)
            {
                await ShowMessageAsync("Feedback", "Contact the operator of your installation or sign in to send feedback.");
                return;
            }
            var accountEmail = string.IsNullOrWhiteSpace(ViewModel.AccountSummary.AccountEmail)
                ? "your Kanban account email"
                : ViewModel.AccountSummary.AccountEmail;
            var apiClient = App.Current.ServiceHost.Services.GetRequiredService<KanbanApiClient>();
            var dialog = new FeedbackDialog(
                apiClient,
                XamlRoot,
                accountEmail,
                GetAppVersionText().Replace("Version ", string.Empty, StringComparison.OrdinalIgnoreCase),
                ViewModel.AccountSummary.ShowCommerce);
            await dialog.ShowAsync();
            if (dialog.WasSubmitted)
            {
                await ShowMessageAsync("Thanks, feedback sent.", "Thanks for helping improve Kanban Tasker.");
            }
        }

        private async Task ShowMessageAsync(string title, string message)
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = message,
                CloseButtonText = "Close",
                XamlRoot = XamlRoot
            };
            await dialog.ShowAsync();
        }

        private async void SaveLocalOpenAiKeyButton_Click(object sender, RoutedEventArgs e)
        {
            var apiKey = LocalOpenAiKeyBox.Password;
            if (ViewModel.SaveLocalOpenAiKeyCommand.CanExecute(apiKey))
            {
                await ViewModel.SaveLocalOpenAiKeyCommand.ExecuteAsync(apiKey);
            }

            LocalOpenAiKeyBox.Password = string.Empty;
        }
        private void ApplyResponsiveLayout(SettingsLayoutMode mode)
        {
            var margin = GetContentMargin(mode);
            var inset = KanbanTasker.WinUI.Helpers.PageContentSpacing.GetHorizontalInset(ActualWidth);
            SettingsContent.Margin = new Thickness(inset, margin.Top, inset, margin.Bottom);
            SettingsContent.Width = Math.Max(0, Math.Min(1120, ActualWidth - 2 * inset));

            if (_layoutMode == mode)
            {
                return;
            }

            _layoutMode = mode;
            var stackCompositeContent = mode != SettingsLayoutMode.Wide;


            ConfigureCompositeCards(stackCompositeContent);
            ConfigureActionPanel(LocalOpenAiActions, stackCompositeContent);
            ConfigureActionPanel(OneDriveBackupActions, stackCompositeContent);
            ConfigureActionPanel(OneDriveRestoreActions, stackCompositeContent);
            ConfigureActionPanel(DiagnosticsActions, stackCompositeContent);

            LocalOpenAiContent.HorizontalAlignment = stackCompositeContent ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
            LocalOpenAiStatusText.HorizontalAlignment = stackCompositeContent ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            SavedLocalAiKeyRemoveButton.HorizontalAlignment = stackCompositeContent ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
            OneDriveAccountContent.HorizontalAlignment = stackCompositeContent ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
            OneDriveAccountText.HorizontalAlignment = stackCompositeContent ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            OneDriveStatusText.HorizontalAlignment = stackCompositeContent ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            CloudOneDriveNoticeContent.HorizontalAlignment = stackCompositeContent ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;

            ConfigureAboutLayout(stackCompositeContent);
            ConfigureUpdatesLayout(stackCompositeContent);
        }

        private void ConfigureCompositeCards(bool stackContent)
        {
            var contentAlignment = stackContent
                ? CommunityToolkit.WinUI.Controls.ContentAlignment.Vertical
                : CommunityToolkit.WinUI.Controls.ContentAlignment.Right;
            foreach (var card in new[]
            {
                AppearanceCard,
                LocalOpenAiCard,
                SavedLocalAiKeyCard,
                OneDriveAccountCard,
                OneDriveBackupActionsCard,
                OneDriveRestoreActionsCard,
                CloudOneDriveNoticeCard,
                UpdatesCard
            })
            {
                card.ContentAlignment = contentAlignment;
                card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            }
        }


    }
}
