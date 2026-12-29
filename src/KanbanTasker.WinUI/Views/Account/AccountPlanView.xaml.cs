using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Presentation.Models;
using CommunityToolkit.WinUI.Controls;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services;
using KanbanTasker.WinUI.Configuration;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.ComponentModel;
using Windows.System;

namespace KanbanTasker.WinUI.Views
{
    public sealed partial class AccountPlanView : Page, IPageSectionNavigator
    {
        private AccountPlanSection? _pendingSection;
        private bool _sectionLayoutQueued;
        private bool _sectionDispatchQueued;
        private AccountPlanSection? _realizationRequested;
        private bool _refreshAfterReturn;
        private DispatcherTimer? _paymentStatusTimer;
        private readonly Windows.UI.ViewManagement.UISettings _uiSettings = new();
        private readonly BackendApiAccessTokenProvider _session;
        private readonly Dictionary<StackPanel, long> _checkoutStatusCallbacks = new();

        private void CheckoutOpeningStatus_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is not StackPanel status || _checkoutStatusCallbacks.ContainsKey(status)) return;
            _checkoutStatusCallbacks[status] = status.RegisterPropertyChangedCallback(
                VisibilityProperty, (_, _) => QueueCheckoutAnnouncement(status));
            var wasVisible = status.Visibility == Visibility.Visible;
            UpdateCheckoutStatus(status);
            if (wasVisible) QueueCheckoutAnnouncement(status);
        }

        private void CheckoutOpeningStatus_Unloaded(object sender, RoutedEventArgs e)
        {
            if (sender is StackPanel status && _checkoutStatusCallbacks.Remove(status, out var token))
                status.UnregisterPropertyChangedCallback(VisibilityProperty, token);
        }

        private void CheckoutOpeningStatus_DataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
        {
            if (sender is StackPanel status && status.IsLoaded) UpdateCheckoutStatus(status);
        }

        private static BillingPlanOption? GetCheckoutPlan(StackPanel status) => status.DataContext switch
        {
            AccountPlanViewModel.CloudBillingPlanDisplayItem { ShowCheckoutButton: true } item => item.CheckoutPlan,
            BillingPlanOption { IsCreditPack: true } pack => pack,
            _ => null
        };

        private void UpdateCheckoutStatus(StackPanel status)
        {
            status.Visibility = ViewModel.IsOpeningCheckoutFor(GetCheckoutPlan(status))
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void QueueCheckoutAnnouncement(StackPanel status)
        {
            if (status.Visibility != Visibility.Visible) return;
            // Announce after the visibility binding has made the live region available.
            DispatcherQueue.TryEnqueueObserved(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!IsLoaded || !status.IsLoaded || status.XamlRoot is null
                    || status.Visibility != Visibility.Visible
                    || !ViewModel.IsOpeningCheckoutFor(GetCheckoutPlan(status))
                    || !ViewModel.StartBillingCheckoutCommand.IsRunning
                    || !AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged)) return;
                var label = status.Children.OfType<TextBlock>().FirstOrDefault();
                if (label is null) return;
                var peer = FrameworkElementAutomationPeer.FromElement(label)
                    ?? FrameworkElementAutomationPeer.CreatePeerForElement(label);
                peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            });
        }

        protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            NavigateToSection(e.Parameter);
        }

        public bool NavigateToSection(object? parameter)
        {
            if (ViewModel.IsCloudWorkspaceTransitionRunning)
            {
                // Retain browser-return refreshes without navigating away from
                // the operation that currently owns the page and account.
                if (parameter is AccountPlanNavigationRequest { RefreshAccount: true })
                {
                    _refreshAfterReturn = true;
                    _pendingSection = AccountPlanNavigationRequest.ResolveSection(parameter);
                }
                return false;
            }
            _pendingSection = AccountPlanNavigationRequest.ResolveSection(parameter);
            // An active sign-in/link command owns its own refresh after the
            // callback completes. Portal/checkout returns reuse the service's
            // newly refreshed snapshot instead of starting another forced load.
            _refreshAfterReturn |= parameter is AccountPlanNavigationRequest { RefreshAccount: true }
                && (parameter is AccountPlanNavigationRequest { RecoverDeletion: true }
                    || !(_pendingSection == AccountPlanSection.Account && ViewModel.IsBillingBusy));
            _realizationRequested = null;
            if (IsLoaded && _refreshAfterReturn) DispatcherQueue.TryEnqueueObserved(RefreshAfterReturn);
            QueueSectionLayout();
            return true;
        }

        private void SectionButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string tag } && Enum.TryParse<AccountPlanSection>(tag, out var section))
                NavigateToSection(section);
        }

        private void PendingPaymentFeedback_CloseButtonClick(InfoBar sender, object args)
        {
            if (ViewModel.DismissPendingPaymentCommand.CanExecute(null))
                ViewModel.DismissPendingPaymentCommand.Execute(null);
        }

        private void QueueSectionLayout()
        {
            if (_pendingSection is null || !IsLoaded) return;
            if (ViewModel.IsCloudWorkspaceTransitionRunning) return;
            if (!_sectionLayoutQueued)
            {
                _sectionLayoutQueued = true;
                LayoutUpdated += SectionLayoutUpdated;
            }
            InvalidateArrange();
            DispatchSectionNavigation();
        }

        private void SectionLayoutUpdated(object? sender, object e) => DispatchSectionNavigation();

        private void DispatchSectionNavigation()
        {
            if (_sectionDispatchQueued) return;
            _sectionDispatchQueued = true;
            // ScrollViewer can defer/reject ChangeView during layout. Perform the
            // one-shot jump after arrange, including when a resize changed card heights.
            if (!DispatcherQueue.TryEnqueueObserved(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                _sectionDispatchQueued = false;
                TryNavigateToSection();
            })) _sectionDispatchQueued = false;
        }

        private void TryNavigateToSection()
        {
            if (!IsLoaded || ViewModel.IsCloudWorkspaceTransitionRunning || _pendingSection is not { } section || AccountPlanContent.ActualHeight <= 0) return;
            var heading = section switch
            {
                AccountPlanSection.CloudWorkspace => CloudWorkspaceHeading,
                AccountPlanSection.Plan => PlanHeading,
                AccountPlanSection.Usage => UsageHeading,
                _ => AccountHeading
            };
            // A resolved signed-out preview is a complete destination, not a
            // pending sign-in. Do not keep stealing focus on later layouts.
            var waitingForAccount = section is AccountPlanSection.Plan or AccountPlanSection.Usage &&
                ViewModel.IsCloudAccountResolving;
            if (heading.ActualHeight <= 0)
            {
                // Offscreen ContentControl templates can be deferred. Request their
                // realization through the containing ScrollViewer, then wait for layout.
                if (_realizationRequested != section)
                {
                    _realizationRequested = section;
                    heading.StartBringIntoView(new BringIntoViewOptions
                    {
                        AnimationDesired = false,
                        VerticalAlignmentRatio = 0
                    });
                }
                return;
            }
            var offset = heading.TransformToVisual(AccountPlanContent).TransformPoint(new Windows.Foundation.Point()).Y;
            var targetOffset = Math.Max(0, offset - 8);
            var accepted = AccountPlanScroller.ChangeView(null, targetOffset, null, true);
            _logger.LogDebug("Account section {Section}: scroll accepted {Accepted}, offset {Offset}, extent {Extent}",
                section, accepted, targetOffset, AccountPlanScroller.ScrollableHeight);
            if (!accepted && Math.Abs(AccountPlanScroller.VerticalOffset - Math.Min(targetOffset, AccountPlanScroller.ScrollableHeight)) > 1) return;
            heading.Focus(FocusState.Programmatic);
            LayoutUpdated -= SectionLayoutUpdated;
            _sectionLayoutQueued = false;
            if (!waitingForAccount) _pendingSection = null;
        }

        private void AccountStateChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(AccountPlanViewModel.ShowDeletionBlockingDialog)
                or nameof(AccountPlanViewModel.IsDeletionInProgress) or nameof(AccountPlanViewModel.AccountDeletionRecoveryMessage))
                DispatcherQueue.TryEnqueueObserved(UpdateDeletionDialog);
            if (e.PropertyName == nameof(AccountPlanViewModel.OpeningCheckoutPlan))
                foreach (var status in _checkoutStatusCallbacks.Keys.ToArray()) UpdateCheckoutStatus(status);
            if (_refreshAfterReturn && !ViewModel.IsBillingBusy && !ViewModel.IsCloudWorkspaceTransitionRunning)
                DispatcherQueue.TryEnqueueObserved(RefreshAfterReturn);
            if (_pendingSection != null && !ViewModel.IsCloudAccountResolving)
                DispatcherQueue.TryEnqueueObserved(QueueSectionLayout);
        }

        private async void RefreshAfterReturn()
        {
            if (!IsLoaded || !_refreshAfterReturn || ViewModel.IsBillingBusy || ViewModel.IsCloudWorkspaceTransitionRunning) return;
            _refreshAfterReturn = false;
            await ViewModel.InitializeAsync(forceBillingRefresh: false);
            QueueSectionLayout();
        }
        public AccountPlanView()
        {
            InitializeComponent();
            _logger = App.Current.ServiceHost.Services.GetRequiredService<ILogger<AccountPlanView>>();
            _session = App.Current.ServiceHost.Services.GetRequiredService<BackendApiAccessTokenProvider>();
            DataContext = App.Current.ServiceHost.Services.GetRequiredService<AccountPlanViewModel>();
            var webBase = App.Current.ServiceHost.Services.GetRequiredService<ClientEnvironmentOptions>().WebBaseUrl;
            CloudWorkspaceDownloadsLink.NavigateUri = new Uri(webBase.TrimEnd('/') + "/workspaces");
            Loaded += AccountPlanView_Loaded;
            Unloaded += AccountPlanView_Unloaded;
            SizeChanged += (_, _) => UpdateResponsiveLayout();
        }
        private AccountPlanViewModel ViewModel => (AccountPlanViewModel)DataContext;
        private async void AccountPlanView_Loaded(object sender, RoutedEventArgs e)
        {
            SubscribeToRegionalAvailability();
            _ = ViewModel.RefreshRegionalAvailabilityAsync();
            ViewModel.RefreshCheckoutReturnPresentation();
            _paymentStatusTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _paymentStatusTimer.Tick -= PaymentStatusTimer_Tick;
            _paymentStatusTimer.Tick += PaymentStatusTimer_Tick;
            _paymentStatusTimer.Start();
            SubscribeToViewModelPrompts();
            ViewModel.PropertyChanged += AccountStateChanged;
            _uiSettings.TextScaleFactorChanged += TextScaleFactorChanged;
            UpdateResponsiveLayout();
            if (_refreshAfterReturn && !ViewModel.IsBillingBusy && !ViewModel.IsCloudWorkspaceTransitionRunning)
            {
                _refreshAfterReturn = false;
                await ViewModel.InitializeAsync(forceBillingRefresh: false);
            }
            else await ViewModel.EnsureInitializedAsync();
            if (!IsLoaded) return;
            UpdateDeletionDialog();
            if (_refreshAfterReturn) RefreshAfterReturn();
            UpdateResponsiveLayout();
            QueueSectionLayout();
        }
        private void AccountPlanView_Unloaded(object sender, RoutedEventArgs e)
        {
            _deletionDialog?.Hide();
            UnsubscribeFromRegionalAvailability();
            _paymentStatusTimer?.Stop();
            if (_paymentStatusTimer is not null) _paymentStatusTimer.Tick -= PaymentStatusTimer_Tick;
            ViewModel.CloudWorkspacePromptRequested -= ViewModel_CloudWorkspacePromptRequested;
            _isPromptSubscribed = false;
            ViewModel.PropertyChanged -= AccountStateChanged;
            _uiSettings.TextScaleFactorChanged -= TextScaleFactorChanged;
            LayoutUpdated -= SectionLayoutUpdated;
            _sectionLayoutQueued = false;
        }
        private bool _isCloudWorkspacePromptOpen;
        private void PaymentStatusTimer_Tick(object? sender, object e)
        {
            ViewModel.RefreshCheckoutReturnPresentation();
        }
        private bool _isPromptSubscribed;
        private AccountPlanLayoutMode? _layoutMode;
        private readonly ILogger<AccountPlanView> _logger;

        protected override void OnNavigatingFrom(Microsoft.UI.Xaml.Navigation.NavigatingCancelEventArgs e)
        {
            base.OnNavigatingFrom(e);
            // The app-scoped owner survives page changes, but editing stays blocked
            // until the running migration reaches a safe recovery or completed state.
            if (ViewModel.IsCloudWorkspaceTransitionRunning) e.Cancel = true;
        }

        private static AccountPlanLayoutMode GetLayoutMode(double width)
        {
            return width < 480
                ? AccountPlanLayoutMode.Narrow
                : width < 1000
                    ? AccountPlanLayoutMode.Compact
                    : AccountPlanLayoutMode.Wide;
        }

        private static Thickness GetContentMargin(AccountPlanLayoutMode mode)
        {
            return mode switch
            {
                AccountPlanLayoutMode.Wide => new Thickness(24, 24, 24, 32),
                AccountPlanLayoutMode.Compact => new Thickness(20, 20, 20, 28),
                AccountPlanLayoutMode.Narrow => new Thickness(16, 16, 16, 24),
                _ => new Thickness(16)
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

        private void ConfigureCloudAccountLayout(bool stackContent)
        {
            Grid.SetColumn(CloudAccountIdentity, 0);
            Grid.SetRow(CloudAccountIdentity, 0);
            Grid.SetColumn(CloudAccountSignOutButton, stackContent ? 0 : 1);
            Grid.SetRow(CloudAccountSignOutButton, stackContent ? 1 : 0);
            CloudAccountSignOutButton.HorizontalAlignment = stackContent ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;

            Grid.SetColumn(CloudBillingEmailContent, 0);
            Grid.SetRow(CloudBillingEmailContent, 0);
            Grid.SetColumn(CloudBillingEmailButton, stackContent ? 0 : 1);
            Grid.SetRow(CloudBillingEmailButton, stackContent ? 1 : 0);
            CloudBillingEmailButton.HorizontalAlignment = stackContent ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        }

        private void ConfigureCurrentPlanLayout(bool stackContent)
        {
            CurrentPlanGrid.ColumnDefinitions.Clear();
            CurrentPlanGrid.RowDefinitions.Clear();
            CurrentPlanGrid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = stackContent ? new GridLength(1, GridUnitType.Star) : new GridLength(180)
            });
            CurrentPlanGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            if (stackContent)
            {
                CurrentPlanGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(CurrentPlanIdentity, 0);
                Grid.SetRow(CurrentPlanIdentity, 0);
                Grid.SetColumn(CurrentPlanManagement, 0);
                Grid.SetRow(CurrentPlanManagement, 1);
                return;
            }

            CurrentPlanGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(CurrentPlanIdentity, 0);
            Grid.SetRow(CurrentPlanIdentity, 0);
            Grid.SetColumn(CurrentPlanManagement, 1);
            Grid.SetRow(CurrentPlanManagement, 0);
        }

        private void ConfigurePlanComparisonLayout(bool stackContent)
        {
            PlanComparisonGrid.ColumnDefinitions.Clear();
            PlanComparisonGrid.RowDefinitions.Clear();
            PlanComparisonGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            PlanComparisonGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            Grid.SetColumn(FreePlanComparisonCard, 0);
            Grid.SetRow(FreePlanComparisonCard, 0);

            if (stackContent)
            {
                PlanComparisonGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(PersonalPlanComparisonCard, 0);
                Grid.SetRow(PersonalPlanComparisonCard, 1);
                return;
            }

            PlanComparisonGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(PersonalPlanComparisonCard, 1);
            Grid.SetRow(PersonalPlanComparisonCard, 0);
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

        private void ConfigureAiCreditLayout(bool stackContent)
        {
            AiCreditDetailsGrid.ColumnDefinitions.Clear();
            AiCreditDetailsGrid.RowDefinitions.Clear();
            AiCreditDetailsGrid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = stackContent ? new GridLength(1, GridUnitType.Star) : new GridLength(1.2, GridUnitType.Star)
            });
            AiCreditDetailsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            if (stackContent)
            {
                AiCreditDetailsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(AiCreditSummary, 0);
                Grid.SetRow(AiCreditSummary, 0);
                Grid.SetColumn(AiCreditActivityPanel, 0);
                Grid.SetRow(AiCreditActivityPanel, 1);
                return;
            }

            AiCreditDetailsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(AiCreditSummary, 0);
            Grid.SetRow(AiCreditSummary, 0);
            Grid.SetColumn(AiCreditActivityPanel, 1);
            Grid.SetRow(AiCreditActivityPanel, 0);
        }

        private void UpdateResponsiveLayout()
        {
            ApplyResponsiveLayout(GetLayoutMode(ActualWidth / Math.Max(1, _uiSettings.TextScaleFactor)));
        }

        private void TextScaleFactorChanged(Windows.UI.ViewManagement.UISettings sender, object args) =>
            DispatcherQueue.TryEnqueueObserved(UpdateResponsiveLayout);

        private enum AccountPlanLayoutMode
        {
            Wide,
            Compact,
            Narrow
        }

        private void SubscribeToViewModelPrompts()
        {
            if (_isPromptSubscribed)
            {
                return;
            }

            ViewModel.CloudWorkspacePromptRequested += ViewModel_CloudWorkspacePromptRequested;
            _isPromptSubscribed = true;
        }

        private async void ViewModel_CloudWorkspacePromptRequested(object? sender, CloudWorkspacePrompt prompt)
        {
            await ShowCloudWorkspaceDialogAsync(prompt);
        }

        private void CloudMigrationInfoBar_CloseButtonClick(InfoBar sender, object args)
        {
            if (ViewModel.DismissCloudMigrationInfoCommand.CanExecute(null))
            {
                ViewModel.DismissCloudMigrationInfoCommand.Execute(null);
            }
        }

        private void IdentityStatusInfoBar_CloseButtonClick(InfoBar sender, object args)
        {
            if (ViewModel.DismissIdentityStatusCommand.CanExecute(null))
            {
                ViewModel.DismissIdentityStatusCommand.Execute(null);
            }
        }

        private async void UseCloudWorkspaceButton_Click(object sender, RoutedEventArgs e)
        {
            await ShowCloudWorkspaceDialogAsync(ViewModel.GetCloudWorkspacePrompt(CloudWorkspacePromptKind.UseExistingCloud));
        }

        private async void SetUpCloudWorkspaceButton_Click(object sender, RoutedEventArgs e)
        {
            await ShowCloudWorkspaceDialogAsync(ViewModel.GetCloudWorkspacePrompt(CloudWorkspacePromptKind.MoveLocalWorkspace));
        }

        private async Task ShowCloudWorkspaceDialogAsync(CloudWorkspacePrompt? prompt)
        {
            if (_isCloudWorkspacePromptOpen || XamlRoot == null || !IsLoaded || prompt == null ||
                !ViewModel.IsCloudWorkspacePromptCurrent(prompt))
            {
                return;
            }

            _isCloudWorkspacePromptOpen = true;
            try
            {
                var owner = ViewModel.CaptureCloudAccountOperation();
                var useExisting = prompt.Kind == CloudWorkspacePromptKind.UseExistingCloud;
                var resume = !useExisting && ViewModel.HasPendingCloudMigration;
                var migrationSummary = useExisting ? null : await ViewModel.GetCloudMigrationConfirmationAsync();
                if (XamlRoot is null || !IsLoaded || !ViewModel.IsCloudWorkspacePromptCurrent(prompt)) return;
                var content = new StackPanel { Spacing = 12, MaxWidth = 480 };
                content.Children.Add(new TextBlock
                {
                    Text = resume
                        ? "Resume the preserved move for this account. The server will be checked before retrying any upload."
                        : "You are signed in, but this device is still using local data. Your local changes are not uploaded to your cloud account.",
                    TextWrapping = TextWrapping.Wrap
                });
                content.Children.Add(new TextBlock
                {
                    Text = resume
                        ? "The original snapshot will be used. Local changes made after that snapshot remain on this device and will not be merged or uploaded. Keep Kanban Tasker open while verification and transfer run."
                        : useExisting
                        ? "Use cloud workspace to open your existing cloud boards and tasks. Your local data stays on this device; it will not be uploaded or merged."
                        : "Move to cloud uploads this device's local workspaces so you can use them on the web and other devices. A safety copy is saved first. If the move fails, local mode stays active.",
                    TextWrapping = TextWrapping.Wrap
                });
                content.Children.Add(new TextBlock
                {
                    Text = $"You can also stay local and choose a cloud action later in {ViewModel.AccountTitle}.",
                    TextWrapping = TextWrapping.Wrap
                });
                if (migrationSummary is not null)
                    content.Children.Add(new TextBlock { Text = migrationSummary, TextWrapping = TextWrapping.Wrap });
                var dialog = new ContentDialog
                {
                    Title = resume ? "Resume your cloud move?" : useExisting ? "Use your cloud workspace?" : "Move local workspace to cloud?",
                    Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                    PrimaryButtonText = resume ? "Resume" : useExisting ? "Use cloud workspace" : "Move to cloud",
                    SecondaryButtonText = "Stay local",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Secondary,
                    XamlRoot = XamlRoot
                };

                var result = await dialog.ShowAsync();
                // Cancel, Escape and programmatic dismissal leave the current mode untouched.
                if (result == ContentDialogResult.None) return;
                if (!ViewModel.IsCloudWorkspacePromptCurrent(prompt) || owner?.AccountId != prompt.UserId
                    || !ViewModel.IsCloudAccountOperationCurrent(owner))
                {
                    return;
                }
                if (result == ContentDialogResult.Primary)
                {
                    var command = useExisting ? ViewModel.UseCloudWorkspaceCommand : ViewModel.SetUpCloudWorkspaceCommand as IAsyncRelayCommand;
                    if (command?.CanExecute(null) == true)
                    {
                        if (useExisting) await command.ExecuteAsync(null);
                        else await RunCloudMoveWithProgressAsync(command);
                    }
                    return;
                }

                if (resume) await ViewModel.StayLocalAfterPendingCloudMoveAsync();
                else ViewModel.RecordStayLocalAfterCloudSignIn();
                if (result == ContentDialogResult.Secondary && ViewModel.IsCloudAccountOperationCurrent(owner))
                {
                    _ = _session.TryReportStayLocalAsync(prompt.UserId, owner.BackendGeneration);
                }
            }
            finally
            {
                _isCloudWorkspacePromptOpen = false;
            }
        }

        private async Task RunCloudMoveWithProgressAsync(IAsyncRelayCommand command)
        {
            var stage = new TextBlock { TextWrapping = TextWrapping.Wrap, DataContext = ViewModel };
            stage.SetBinding(TextBlock.TextProperty, new Microsoft.UI.Xaml.Data.Binding
            {
                Path = new PropertyPath(nameof(AccountPlanViewModel.CloudMigrationProgressText)),
                Mode = Microsoft.UI.Xaml.Data.BindingMode.OneWay
            });
            var content = new StackPanel { Spacing = 16, MaxWidth = 440 };
            content.Children.Add(new ProgressRing { IsActive = true, Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Left });
            content.Children.Add(stage);
            content.Children.Add(new TextBlock
            {
                Text = "Keep Kanban Tasker open. Your local data is being preserved. Sign-out, account changes and editing are unavailable while the move runs.",
                TextWrapping = TextWrapping.Wrap
            });
            var dialog = new ContentDialog { Title = "Moving your local data to cloud…", Content = content, XamlRoot = XamlRoot };
            var running = true;
            dialog.Closing += (_, args) => args.Cancel = running;
            var shown = dialog.ShowAsync().AsTask();
            try { await command.ExecuteAsync(null); }
            finally
            {
                running = false;
                if (!shown.IsCompleted) dialog.Hide();
                try { await shown; }
                catch (OperationCanceledException) { /* Expected dialog teardown; durable recovery remains with the command. */ }
                catch (Exception error)
                {
                    // Do not log exception messages: they may include local migration paths or account data.
                    _logger.LogWarning("Cloud migration progress dialog failed to close normally ({ErrorType}, {HResult}). Durable recovery state is retained.",
                        error.GetType().Name, error.HResult);
                }
            }
        }

        private async void SignOutCloudAccountButton_Click(object sender, RoutedEventArgs e)
        {
            var confirmation = ViewModel.CaptureCloudSignOutConfirmation();
            var dialog = new ContentDialog
            {
                Title = "Sign out of cloud on this device?",
                Content = "This device will return to local workspace data. Your cloud workspace is not deleted.",
                PrimaryButtonText = "Sign out",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot
            };

            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                await ViewModel.SignOutCloudAccountForConfirmationAsync(confirmation);
            }
        }

        private async void ChangeBillingEmailButton_Click(object sender, RoutedEventArgs e)
        {
            var account = ViewModel.CaptureCloudAccountOperation();
            if (account == null) return;
            if (ViewModel.VerifiedBillingEmailOptions.Count == 0)
            {
                var unavailableDialog = new ContentDialog
                {
                    Title = "No verified sign-in email",
                    Content = "Link a verified Microsoft, Apple, or Google sign-in method before changing the billing email.",
                    CloseButtonText = "Close",
                    XamlRoot = XamlRoot
                };
                await unavailableDialog.ShowAsync();
                return;
            }

            var selector = new ComboBox
            {
                MinWidth = 320,
                ItemsSource = ViewModel.VerifiedBillingEmailOptions.ToArray(),
                SelectedItem = ViewModel.VerifiedBillingEmailOptions.Contains(ViewModel.BillingEmailText)
                    ? ViewModel.BillingEmailText
                    : ViewModel.VerifiedBillingEmailOptions[0]
            };

            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(new TextBlock
            {
                Text = "Choose a verified linked sign-in email for receipts and billing notices.",
                TextWrapping = TextWrapping.WrapWholeWords
            });
            content.Children.Add(selector);

            var dialog = new ContentDialog
            {
                Title = "Change billing email",
                Content = content,
                PrimaryButtonText = "Save",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot
            };

            if (await dialog.ShowAsync() == ContentDialogResult.Primary &&
                selector.SelectedItem is string email)
            {
                await ViewModel.UpdateBillingContactAsync(email, account);
            }
        }

        private async void RepairLocalSaveButton_Click(object sender, RoutedEventArgs e)
        {
            var recovery = ViewModel.LocalSaveRecovery;
            var owner = ViewModel.CaptureLocalSaveRecoveryOwner();
            if (recovery is not { CanRepair: true } || ViewModel.IsBillingBusy) return;
            var dialog = new ContentDialog
            {
                Title = "Repair interrupted local save?",
                Content = new TextBlock { Text = recovery.Message, TextWrapping = TextWrapping.WrapWholeWords },
                PrimaryButtonText = "Back up and repair",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot
            };
            dialog.PrimaryButtonClick += async (_, args) =>
            {
                args.Cancel = true;
                var deferral = args.GetDeferral();
                try
                {
                    dialog.IsPrimaryButtonEnabled = false;
                    dialog.CloseButtonText = string.Empty;
                    dialog.PrimaryButtonText = "Repairing...";
                    await ViewModel.RepairLocalSaveAsync(recovery, owner);
                    dialog.Hide();
                }
                finally { deferral.Complete(); }
            };
            await dialog.ShowAsync();
        }

        private async void SaveCloudWorkspacesLocallyButton_Click(object sender, RoutedEventArgs e)
        {
            var account = ViewModel.CaptureCloudAccountOperation();
            if (!ViewModel.IsCloudAccountOperationCurrent(account)) return;
            var statusText = new TextBlock
            {
                Text = "Kanban Tasker will save a safety copy of the current local database, then update this device to use a local copy of your Kanban cloud workspaces. This is not a merge: local-only changes are not copied into cloud or combined with cloud data. Cloud data is not deleted.",
                TextWrapping = TextWrapping.WrapWholeWords
            };
            var progress = new ProgressRing
            {
                Width = 24,
                Height = 24,
                IsActive = false,
                Visibility = Visibility.Collapsed
            };
            var content = new StackPanel
            {
                MinWidth = 360,
                Spacing = 12,
                Children =
                {
                    statusText,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 10,
                        Children =
                        {
                            progress,
                            new TextBlock
                            {
                                Text = "This can take a moment if the workspace has attachments.",
                                VerticalAlignment = VerticalAlignment.Center,
                                TextWrapping = TextWrapping.WrapWholeWords
                            }
                        }
                    }
                }
            };

            var dialog = new ContentDialog
            {
                Title = "Move this device to local mode?",
                Content = content,
                PrimaryButtonText = "Move to local",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot
            };

            dialog.PrimaryButtonClick += async (_, args) =>
            {
                args.Cancel = true;
                var deferral = args.GetDeferral();
                try
                {
                    dialog.IsPrimaryButtonEnabled = false;
                    dialog.CloseButtonText = string.Empty;
                    dialog.PrimaryButtonText = "Moving...";
                    statusText.Text = "Moving this device to local mode...";
                    progress.Visibility = Visibility.Visible;
                    progress.IsActive = true;

                    await ViewModel.SaveCloudWorkspacesLocallyForAccountAsync(account);

                    dialog.Hide();
                }
                finally
                {
                    progress.IsActive = false;
                    deferral.Complete();
                }
            };

            await dialog.ShowAsync();
        }

        private async void DeleteAccountButton_Click(object sender, RoutedEventArgs e)
        {
            if (!ViewModel.CanDeleteCloudAccount)
            {
                return;
            }

            var deletionAccount = ViewModel.CaptureCloudAccountOperation();
            var summary = await ViewModel.LoadAccountDeletionSummaryAsync();
            if (!ViewModel.IsCloudAccountOperationCurrent(deletionAccount))
            {
                await ShowMessageAsync("Account changed", "Review account deletion again for the current signed-in account. No deletion was started.");
                return;
            }
            if (summary == null)
            {
                await ShowMessageAsync("Could not prepare deletion", "Kanban Tasker could not load the deletion summary. Check your connection and try again.");
                return;
            }

            var confirmationBox = new TextBox
            {
                PlaceholderText = summary.ConfirmationText,
                MinWidth = 320
            };
            var saveLocalCheckBox = new CheckBox
            {
                Content = "Move this device to local mode before deleting",
                Visibility = ViewModel.CanSaveCloudBeforeAccountDeletion ? Visibility.Visible : Visibility.Collapsed
            };

            var dialog = new ContentDialog
            {
                Title = "Delete Kanban cloud account?",
                Content = BuildAccountDeletionDialogContent(summary, saveLocalCheckBox, confirmationBox),
                PrimaryButtonText = "Delete account",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }

            var confirmation = confirmationBox.Text?.Trim() ?? string.Empty;
            if (!ViewModel.IsCloudAccountOperationCurrent(deletionAccount))
            {
                await ShowMessageAsync("Account changed", "Review account deletion again for the current signed-in account. No deletion was started.");
                return;
            }
            if (!confirmation.Equals(summary.ConfirmationText, StringComparison.Ordinal))
            {
                await ShowMessageAsync("Confirmation did not match", $"Type {summary.ConfirmationText} to delete the cloud account.");
                return;
            }

            var saveLocalFirst = saveLocalCheckBox.IsChecked == true && ViewModel.CanSaveCloudBeforeAccountDeletion;
            if (saveLocalFirst && !await ViewModel.SaveCloudWorkspacesLocallyForAccountDeletionAsync(deletionAccount))
            {
                if (!ViewModel.IsCloudAccountOperationCurrent(deletionAccount))
                    await ShowMessageAsync("Account changed", "Review account deletion again for the current signed-in account. No deletion was started.");
                else
                    await ShowMessageAsync("Move to local failed", "The cloud account was not deleted because Kanban Tasker could not move this device to local mode first.");
                return;
            }

            var deleteResult = await ViewModel.DeleteCloudAccountAsync(confirmation, saveLocalFirst, deletionAccount);
            if (ViewModel.HasPendingAccountDeletion) { UpdateDeletionDialog(); return; }
            await CloseDeletionDialogAsync();
            if (!ViewModel.CanPresentCloudAccountDeletionResult(deletionAccount)
                && !ViewModel.IsCloudAccountOperationCurrent(deletionAccount))
            {
                await ShowMessageAsync("Account changed", "Account deletion was requested for the previous session. Its result cannot be shown as the current account's status. Review that account before taking further action.");
                return;
            }
            if (deleteResult == null)
            {
                await ShowMessageAsync(ViewModel.HasPendingAccountDeletion ? "Check account deletion status" : "Account was not deleted",
                    ViewModel.HasPendingAccountDeletion ? ViewModel.AccountDeletionRecoveryMessage
                        : "Kanban Tasker could not complete account deletion. No local data was deleted.");
                return;
            }

            var message = deleteResult.Warnings.Count > 0
                ? $"{deleteResult.Message}\n\n{string.Join("\n", deleteResult.Warnings)}"
                : deleteResult.Message;
            await ShowMessageAsync(deleteResult.Deleted ? "Account deleted" : ViewModel.HasPendingAccountDeletion
                ? "Account deletion is processing" : "Account was not deleted", message);
        }

        private static StackPanel BuildAccountDeletionDialogContent(
            AccountDeletionSummaryDto summary,
            CheckBox saveLocalCheckBox,
            TextBox confirmationBox)
        {
            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(new TextBlock
            {
                Text = "This permanently deletes your Kanban cloud account data where this account is the only member. Shared workspaces stay available to remaining members.",
                TextWrapping = TextWrapping.WrapWholeWords
            });
            content.Children.Add(new TextBlock
            {
                Text = $"Cloud data: {summary.WorkspaceCount:N0} workspaces, {summary.BoardCount:N0} boards, {summary.TaskCount:N0} tasks, {summary.ListCount:N0} lists.",
                TextWrapping = TextWrapping.WrapWholeWords
            });
            content.Children.Add(new InfoBar
            {
                IsOpen = true,
                Severity = InfoBarSeverity.Informational,
                Message = "Local SQLite data and OneDrive backup packages are not deleted by cloud account deletion."
            });

            if (summary.ConnectedMicrosoftTodoCount > 0)
            {
                content.Children.Add(new TextBlock
                {
                    Text = "Microsoft To Do connection tokens and cached To Do data for this Kanban account will be removed.",
                    TextWrapping = TextWrapping.WrapWholeWords
                });
            }

            if (summary.BillingRequiresExternalSubscriptionManagement)
            {
                content.Children.Add(new InfoBar
                {
                    IsOpen = true,
                    Severity = InfoBarSeverity.Warning,
                    Message = string.IsNullOrWhiteSpace(summary.ExternalSubscriptionManagementMessage)
                        ? "Deleting Kanban does not cancel subscriptions managed by an external store. Cancel with the original provider to stop future billing."
                        : summary.ExternalSubscriptionManagementMessage
                });

                if (IsGooglePlayManaged(summary))
                {
                    var manageGooglePlayButton = new Button
                    {
                        Content = "Manage in Google Play",
                        HorizontalAlignment = HorizontalAlignment.Left
                    };
                    manageGooglePlayButton.Click += async (_, _) =>
                        await Launcher.LaunchUriAsync(new Uri("https://play.google.com/store/account/subscriptions"));
                    content.Children.Add(manageGooglePlayButton);
                }
            }
            else if (summary.BillingCanCancelSubscription)
            {
                content.Children.Add(new InfoBar
                {
                    IsOpen = true,
                    Severity = InfoBarSeverity.Informational,
                    Message = "Billing will cancel supported active subscriptions as part of deletion."
                });
            }

            content.Children.Add(saveLocalCheckBox);
            content.Children.Add(new TextBlock
            {
                Text = $"Type {summary.ConfirmationText} to confirm.",
                TextWrapping = TextWrapping.WrapWholeWords
            });
            content.Children.Add(confirmationBox);
            return content;
        }

        private async void UnlinkIdentityButton_Click(object sender, RoutedEventArgs e)
        {
            var account = ViewModel.CaptureCloudAccountOperation();
            if (!ViewModel.IsCloudAccountOperationCurrent(account)) return;
            if (sender is not Button { DataContext: AccountPlanViewModel.UserIdentityDisplayItem targetIdentity })
            {
                return;
            }

            var choices = ViewModel.GetUnlinkVerifiers(targetIdentity)
                .Select(identity => new IdentityVerificationChoice(identity))
                .ToList();
            if (choices.Count == 0)
            {
                await ShowMessageAsync(
                    "Sign-in method cannot be removed",
                    "Link another enabled sign-in method before removing this one.");
                return;
            }

            var selector = new ComboBox
            {
                MinWidth = 320,
                ItemsSource = choices,
                DisplayMemberPath = nameof(IdentityVerificationChoice.Label),
                SelectedItem = choices.FirstOrDefault(choice => choice.Identity.IsCurrentSessionIdentity) ?? choices[0]
            };
            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(new TextBlock
            {
                Text = "Choose a linked sign-in method that will remain on the account. Devices signed in through the removed identity will be signed out.",
                TextWrapping = TextWrapping.WrapWholeWords
            });
            content.Children.Add(selector);

            var dialog = new ContentDialog
            {
                Title = $"Unlink {targetIdentity.ProviderName}?",
                Content = content,
                PrimaryButtonText = "Verify and unlink",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot
            };

            if (await dialog.ShowAsync() == ContentDialogResult.Primary &&
                selector.SelectedItem is IdentityVerificationChoice selected)
            {
                await ViewModel.UnlinkIdentityAsync(targetIdentity, selected.Identity, account);
            }
        }

        private static bool IsGooglePlayManaged(AccountDeletionSummaryDto summary) =>
            IsGooglePlayValue(summary.BillingProvider) || IsGooglePlayValue(summary.BillingManagementMode);

        private static bool IsGooglePlayValue(string? value)
        {
            var normalized = value?.Trim().ToLowerInvariant();
            return normalized is "google_play" or "googleplay" or "google play" or "play_store" or "play store";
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

        private sealed record IdentityVerificationChoice(AccountPlanViewModel.UserIdentityDisplayItem Identity)
        {
            public string Label => $"{Identity.ProviderName} ({Identity.Email})";
        }

        private void ApplyResponsiveLayout(AccountPlanLayoutMode mode)
        {
            var margin = GetContentMargin(mode);
            var inset = KanbanTasker.WinUI.Helpers.PageContentSpacing.GetHorizontalInset(ActualWidth);
            AccountPlanContent.Margin = new Thickness(inset, margin.Top, inset, margin.Bottom);
            AccountPlanHeader.Margin = new Thickness(inset, 8, inset, 0);
            var contentWidth = Math.Max(0, Math.Min(1120, ActualWidth - 2 * inset));
            AccountPlanContent.Width = contentWidth;
            AccountPlanHeader.Width = contentWidth;

            if (_layoutMode == mode)
            {
                return;
            }

            _layoutMode = mode;
            var stackCompositeContent = mode != AccountPlanLayoutMode.Wide;

            CreditPackLayout.MaximumRowsOrColumns = stackCompositeContent ? 1 : 2;

            ConfigureCompositeCards(stackCompositeContent);
            ConfigureActionPanel(WorkspaceDataModeActions, stackCompositeContent);
            ConfigureActionPanel(LocalWorkspaceActions, stackCompositeContent);
            ConfigureActionPanel(CloudIdentityActions, stackCompositeContent);
            ConfigureActionPanel(LockedBillingActions, stackCompositeContent);
            ConfigureActionPanel(EnvironmentAccessDeniedActions, stackCompositeContent);
            ConfigureActionPanel(UnavailableBillingActions, stackCompositeContent);
            ConfigureActionPanel(CurrentPlanActions, stackCompositeContent);

            ConfigureCloudAccountLayout(stackCompositeContent);

            ConfigureCurrentPlanLayout(stackCompositeContent);
            ConfigurePlanComparisonLayout(stackCompositeContent);
            ConfigureSequentialGrid(AccessMetricsGrid, mode == AccountPlanLayoutMode.Wide ? 5 : mode == AccountPlanLayoutMode.Compact ? 2 : 1);
            ConfigureAiCreditLayout(stackCompositeContent);
            ConfigureCreditLabelValues(IncludedCreditBreakdown, mode == AccountPlanLayoutMode.Narrow);
            ConfigureCreditLabelValues(AiCreditUsageBreakdown, mode == AccountPlanLayoutMode.Narrow);
        }

        private static void ConfigureCreditLabelValues(Grid grid, bool stackValues)
        {
            ConfigureSequentialGrid(grid, stackValues ? 1 : 2);
            // Size the label column to its content, not half the card. Values stay
            // beside their labels, with the remaining width available for wrapping.
            if (!stackValues) grid.ColumnDefinitions[0].Width = GridLength.Auto;
            for (var index = 0; index < grid.Children.Count; index++)
            {
                if (grid.Children[index] is TextBlock text)
                {
                    text.HorizontalAlignment = HorizontalAlignment.Left;
                    text.Margin = new Thickness(0, stackValues && index > 0 && index % 2 == 0 ? 8 : 0, 0, 0);
                    text.TextWrapping = TextWrapping.Wrap;
                }
            }
        }

        private void ConfigureCompositeCards(bool stackContent)
        {
            var contentAlignment = stackContent
                ? CommunityToolkit.WinUI.Controls.ContentAlignment.Vertical
                : CommunityToolkit.WinUI.Controls.ContentAlignment.Right;
            foreach (var card in new[]
            {
                WorkspaceDataModeCard,
                BillingResolvingCard,
                LocalWorkspaceCard,
                CloudAccountCard,
                AccountDeletionCard,
                LockedBillingCard,
                EnvironmentAccessDeniedCard,
                UnavailableBillingCard,
                BillingDetailsResolvingCard,
                CurrentPlanCard,
            })
            {
                card.ContentAlignment = contentAlignment;
                card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            }
            CloudAccountCard.ContentAlignment = CommunityToolkit.WinUI.Controls.ContentAlignment.Vertical;
        }


    }
}
