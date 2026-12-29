using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Services.Billing;

public interface IBillingBrowserLauncher
{
    Task<bool> LaunchAsync(string url, System.Func<bool>? isOwnerCurrent = null);
}
