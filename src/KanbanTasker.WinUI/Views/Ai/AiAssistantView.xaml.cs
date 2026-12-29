using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.WinUI.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Specialized;
using System.Collections.Generic;
using System.Linq;
using Windows.ApplicationModel.DataTransfer;
using Microsoft.UI.Xaml.Media;

namespace KanbanTasker.WinUI.Views;

public sealed partial class AiAssistantView : Page
{
    private bool _isChatScrollQueued;
    private bool _pendingScrollDisableAnimation;
    private bool _hideChatDuringPendingScroll;
    private ScrollViewer? _chatScrollViewer;
    private ListView? _chatScrollViewerOwner;
    private readonly Dictionary<ScrollViewer, double> _conversationScrollOffsets = new();
    private readonly Dictionary<ScrollViewer, double> _historyScrollOffsets = new();

    public AiAssistantViewModel ViewModel { get; }

    public AiAssistantView()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            var inset = PageContentSpacing.GetHorizontalInset(e.NewSize.Width);
            WideLayoutRoot.Padding = new Thickness(inset, 8, inset, 20);
            CompactLayoutRoot.Padding = new Thickness(inset, 8, inset, 12);
        };
        ViewModel = App.Current.ServiceHost.Services.GetRequiredService<AiAssistantViewModel>();
        DataContext = ViewModel;
        ViewModel.Messages.CollectionChanged += Messages_CollectionChanged;
        ViewModel.ScrollToBottomRequested += ViewModel_ScrollToBottomRequested;
        ViewModel.HistoryReconciliationStarting += CaptureHistoryScroll;
        ViewModel.HistoryReconciliationCompleted += RestoreHistoryScroll;
        ViewModel.ConversationWindowChanging += CaptureConversationScroll;
        ViewModel.ConversationWindowChanged += RestoreConversationScroll;
        Unloaded += AiAssistantView_Unloaded;
        Loaded += AiAssistantView_Loaded;
        Unloaded += RegionViewUnloaded;
    }

    private Window? _regionWindow;

    private async void AiAssistantView_Loaded(object sender, RoutedEventArgs e)
    {
        RegionViewUnloaded(sender, e);
        _regionWindow = App.MainWindow;
        if (_regionWindow is not null) _regionWindow.Activated += RegionWindowActivated;
        Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged += RegionNetworkChanged;
        await ViewModel.RefreshRegionalAvailabilityAsync();
    }

    private void RegionViewUnloaded(object sender, RoutedEventArgs e)
    {
        Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged -= RegionNetworkChanged;
        if (_regionWindow is not null) _regionWindow.Activated -= RegionWindowActivated;
        _regionWindow = null;
    }

    private async void RegionWindowActivated(object sender, WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState != WindowActivationState.Deactivated)
            await ViewModel.RefreshRegionalAvailabilityAsync();
    }

    private void RegionNetworkChanged(object sender) =>
        DispatcherQueue.TryEnqueueObserved(async () => await ViewModel.RefreshRegionalAvailabilityAsync());

    private void PromptButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string prompt })
        {
            ViewModel.Prompt = prompt;
        }
    }

    private async void KoraResult_LinkClicked(object? sender, CommunityToolkit.WinUI.Controls.LinkClickedEventArgs e)
    {
        // The installed Markdown control resolves root-relative links to its ms-appx base.
        const string packageOrigin = "ms-appx://";
        var value = e.Uri?.OriginalString;
        if (value?.StartsWith(packageOrigin + "/boards?", StringComparison.Ordinal) == true) value = value[packageOrigin.Length..];
        if (value?.StartsWith("/boards?", StringComparison.Ordinal) != true) return;
        e.Handled = true;
        if (sender is FrameworkElement markdown && e.Uri is { } uri)
            KanbanTasker.WinUI.Helpers.HandledMarkdownLink.RestoreAfterClick(markdown, uri);
        var target = KanbanTasker.Presentation.Models.KoraTaskLink.Parse(value);
        if (target is null)
        {
            ViewModel.ShowInteractionNotice("This task link is unavailable.");
            return;
        }
        await ViewModel.OpenReadResultTaskAsync(target);
    }

    private async void DeleteConversationButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AiConversationSummaryDto conversation } ||
            !ViewModel.DeleteConversationCommand.CanExecute(conversation))
        {
            return;
        }

        var title = string.IsNullOrWhiteSpace(conversation.Title) ? "Untitled chat" : conversation.Title;
        var dialog = new ContentDialog
        {
            Title = "Delete chat?",
            Content = $"This deletes \"{title}\" and its message history. This cannot be undone.",
            PrimaryButtonText = "Delete chat",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = RootGrid.XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            await ViewModel.DeleteConversationCommand.ExecuteAsync(conversation);
        }
    }

    private async void DeleteCloudHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.DeleteCloudHistoryCommand.CanExecute(null))
        {
            return;
        }

        var account = ViewModel.CaptureCloudHistoryAccount();
        var dialog = new ContentDialog
        {
            Title = "Delete Kora conversation history?",
            Content = "This deletes stored cloud Kora chats for your account across workspaces. It cannot be undone.",
            PrimaryButtonText = "Delete history",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = RootGrid.XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            await ViewModel.DeleteCloudHistoryCommand.ExecuteAsync(account);
        }
    }

    private async void ConversationListView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is AiConversationSummaryDto conversation &&
            ViewModel.SelectConversationCommand.CanExecute(conversation))
        {
            await ViewModel.SelectConversationCommand.ExecuteAsync(conversation);
        }
    }

    private void ConversationListView_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not ListView list || FindDescendant<ScrollViewer>(list) is not { } scroll
            || _conversationScrollOffsets.ContainsKey(scroll)) return;
        _conversationScrollOffsets.Add(scroll, scroll.VerticalOffset);
        AttachHistoryViewport(list, scroll, conversations: true);
    }

    private void CopyAssistantMessageButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string content } ||
            string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        var package = new DataPackage();
        package.SetText(content);
        Clipboard.SetContent(package);
        ViewModel.NotifyResponseCopied();
    }

    private void Messages_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (ViewModel.IsReconcilingHistory) return;
        if (e.Action is not NotifyCollectionChangedAction.Add and not NotifyCollectionChangedAction.Reset)
        {
            return;
        }

        QueueScrollToBottom(disableAnimation: false, hideUntilScrolled: false);
    }

    private void CaptureHistoryScroll()
    {
        foreach (var viewport in _messageViewports.Values) viewport.Capture();
    }

    private void ChatMessagesListView_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not ListView list) return;
        var scroll = ReferenceEquals(list, ChatMessagesListViewCompact)
            ? CompactLayoutScrollViewer : FindDescendant<ScrollViewer>(list);
        if (scroll is null || _historyScrollOffsets.ContainsKey(scroll)) return;
        _historyScrollOffsets[scroll] = scroll.VerticalOffset;
        AttachHistoryViewport(list, scroll, conversations: false);
    }

    private void RestoreHistoryScroll()
    {
        var generation = ViewModel.MessageWindowGeneration;
        var conversation = ViewModel.SelectedConversationId;
        foreach (var viewport in _messageViewports.Values)
            viewport.Restore(() => ViewModel.OwnsMessageWindow(generation) && ViewModel.SelectedConversationId == conversation);
    }

    private void ViewModel_ScrollToBottomRequested(bool disableAnimation)
    {
        QueueScrollToBottom(disableAnimation, hideUntilScrolled: disableAnimation);
    }

    private void QueueScrollToBottom(bool disableAnimation, bool hideUntilScrolled)
    {
        _pendingScrollDisableAnimation |= disableAnimation;
        _hideChatDuringPendingScroll |= hideUntilScrolled;
        var chatMessagesListView = GetActiveChatMessagesListView();
        if (hideUntilScrolled)
        {
            chatMessagesListView.Opacity = 0;
        }

        if (_isChatScrollQueued)
        {
            return;
        }

        _isChatScrollQueued = true;
        DispatcherQueue.TryEnqueueObserved(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
        {
            DispatcherQueue.TryEnqueueObserved(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                var disableAnimationForScroll = _pendingScrollDisableAnimation;
                var shouldRestoreOpacity = _hideChatDuringPendingScroll;
                _pendingScrollDisableAnimation = false;
                _hideChatDuringPendingScroll = false;
                _isChatScrollQueued = false;

                try
                {
                    var activeChatMessagesListView = GetActiveChatMessagesListView();
                    activeChatMessagesListView.UpdateLayout();
                    if (!ReferenceEquals(_chatScrollViewerOwner, activeChatMessagesListView))
                    {
                        _chatScrollViewer = null;
                        _chatScrollViewerOwner = activeChatMessagesListView;
                    }

                    _chatScrollViewer ??= FindDescendant<ScrollViewer>(activeChatMessagesListView);
                    if (_chatScrollViewer is not null)
                    {
                        _chatScrollViewer.ChangeView(
                            horizontalOffset: null,
                            verticalOffset: _chatScrollViewer.ScrollableHeight,
                            zoomFactor: null,
                            disableAnimation: disableAnimationForScroll);
                        return;
                    }

                    var message = ViewModel.Messages.LastOrDefault();
                    if (message is not null)
                    {
                        activeChatMessagesListView.ScrollIntoView(message);
                    }
                }
                finally
                {
                    if (shouldRestoreOpacity)
                    {
                        GetActiveChatMessagesListView().Opacity = 1;
                    }
                }
            });
        });
    }

    private ListView GetActiveChatMessagesListView()
    {
        return CompactLayoutScrollViewer.Visibility == Visibility.Visible
            ? ChatMessagesListViewCompact
            : ChatMessagesListView;
    }

    private void AiAssistantView_Unloaded(object sender, RoutedEventArgs e)
    {
        _historyScrollOffsets.Clear();
        _conversationScrollOffsets.Clear();
        DetachHistoryViewports();
        ViewModel.ConversationPages.CancelPendingRead();
        ViewModel.CancelHistoryRead();
        ViewModel.CancelContextReads();
        ViewModel.CancelActiveRequest();
        ViewModel.Messages.CollectionChanged -= Messages_CollectionChanged;
        ViewModel.ScrollToBottomRequested -= ViewModel_ScrollToBottomRequested;
        ViewModel.HistoryReconciliationStarting -= CaptureHistoryScroll;
        ViewModel.HistoryReconciliationCompleted -= RestoreHistoryScroll;
        ViewModel.ConversationWindowChanging -= CaptureConversationScroll;
        ViewModel.ConversationWindowChanged -= RestoreConversationScroll;
        Unloaded -= AiAssistantView_Unloaded;
    }

    private static T? FindDescendant<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                return match;
            }

            var descendant = FindDescendant<T>(child);
            if (descendant is not null)
            {
                return descendant;
            }
        }

        return null;
    }
}
