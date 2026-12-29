using KanbanTasker.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Views.Dialogs;

internal static class PlanLimitDialog
{
    public static async Task<bool> ShowAsync(XamlRoot root, string title, string message)
    {
        var account = App.Current.ServiceHost.Services.GetRequiredService<AccountPlanViewModel>();
        var offerPlans = account.ShowHostedPlanAction;
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = message,
            CloseButtonText = offerPlans ? "Not now" : "Close",
            DefaultButton = offerPlans ? ContentDialogButton.Primary : ContentDialogButton.Close
        };
        if (offerPlans) dialog.PrimaryButtonText = "View plans";

        var action = await dialog.ShowAsync();
        return action == ContentDialogResult.Primary && offerPlans && account.ShowHostedPlanAction;
    }
}
