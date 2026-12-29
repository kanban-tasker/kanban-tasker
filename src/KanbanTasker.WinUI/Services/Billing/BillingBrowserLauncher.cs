using System;
using System.Diagnostics;
using System.Threading.Tasks;
using KanbanTasker.Shared.Services;
using Windows.System;

namespace KanbanTasker.WinUI.Services.Billing;

public sealed class BillingBrowserLauncher : IBillingBrowserLauncher
{
    public async Task<bool> LaunchAsync(string url, Func<bool>? isOwnerCurrent = null)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        try
        {
            EnsureOwner(isOwnerCurrent);
            return await Launcher.LaunchUriAsync(uri);
        }
        catch (ClientBillingAccountChangedException) { throw; }
        catch
        {
            // A delayed primary failure must not start another navigation for an old account.
            EnsureOwner(isOwnerCurrent);
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    private static void EnsureOwner(Func<bool>? isOwnerCurrent)
    {
        if (isOwnerCurrent?.Invoke() == false)
            throw new ClientBillingAccountChangedException("The cloud account changed before browser navigation.");
    }
}
