using System;
using KanbanTasker.WinUI.Helpers;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace KanbanTasker.WinUI.Controls.KanbanBoard;

public sealed partial class KanbanColumnControl
{
    private readonly DelayedLoadingIndicator _loadingIndicator = new();
    private DispatcherQueueTimer? _loadingIndicatorTimer;

    private void ResetLoadingIndicator()
    {
        _loadingIndicatorTimer?.Stop();
        _loadingIndicator.Cancel();

        ColumnLoadingIndicator.IsActive = false;
        ColumnLoadingIndicator.Visibility = Visibility.Collapsed;
        ColumnLoadingStatus.Visibility = Visibility.Collapsed;
        ColumnCountSummary.Visibility = Visibility.Visible;
    }

    private void UpdateLoadingIndicator()
    {
        if (!IsLoaded || Column is not { IsPaged: true, IsLoading: true })
        {
            ResetLoadingIndicator();

            return;
        }

        var now = DateTimeOffset.UtcNow;
        _loadingIndicator.SetLoading(true, now);

        var visible = _loadingIndicator.IsVisible(now);
        ColumnLoadingIndicator.IsActive = visible;
        ColumnLoadingIndicator.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        ColumnLoadingStatus.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        ColumnCountSummary.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;

        if (visible)
        {
            _loadingIndicatorTimer?.Stop();
        }
        else
        {
            if (_loadingIndicatorTimer is null)
            {
                _loadingIndicatorTimer = DispatcherQueue.CreateTimer();
                _loadingIndicatorTimer.Interval = DelayedLoadingIndicator.Delay;
                _loadingIndicatorTimer.IsRepeating = false;
                _loadingIndicatorTimer.Tick += (_, _) => UpdateLoadingIndicator();
            }

            if (!_loadingIndicatorTimer.IsRunning)
            {
                _loadingIndicatorTimer.Start();
            }
        }
    }
}
