using Microsoft.UI.Xaml;

namespace KanbanTasker.WinUI.Views;

public sealed partial class AccountPlanView
{
    private Window? _regionWindow;

    private void SubscribeToRegionalAvailability()
    {
        UnsubscribeFromRegionalAvailability();
        _regionWindow = App.MainWindow;
        if (_regionWindow is not null) _regionWindow.Activated += RegionalWindowActivated;
        Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged += RegionalNetworkChanged;
    }

    private void UnsubscribeFromRegionalAvailability()
    {
        Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged -= RegionalNetworkChanged;
        if (_regionWindow is not null) _regionWindow.Activated -= RegionalWindowActivated;
        _regionWindow = null;
    }

    private async void RegionalWindowActivated(object sender, WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState != WindowActivationState.Deactivated)
            await ViewModel.RefreshRegionalAvailabilityAsync();
    }

    private void RegionalNetworkChanged(object sender) =>
        DispatcherQueue.TryEnqueueObserved(async () => await ViewModel.RefreshRegionalAvailabilityAsync());
}
