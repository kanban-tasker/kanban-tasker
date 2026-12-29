using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Views;

public sealed partial class AccountPlanView
{
    private ContentDialog? _deletionDialog;
    private Task? _deletionDialogTask;
    private TextBlock? _deletionDialogMessage;
    private ProgressRing? _deletionDialogProgress;

    private void UpdateDeletionDialog()
    {
        if (!IsLoaded || XamlRoot is null) return;
        if (!ViewModel.ShowDeletionBlockingDialog)
        {
            _deletionDialog?.Hide();
            return;
        }
        var opening = _deletionDialog is null;
        if (opening)
        {
            _deletionDialogMessage = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 480 };
            _deletionDialogProgress = new ProgressRing { Width = 28, Height = 28, HorizontalAlignment = HorizontalAlignment.Left };
            var content = new StackPanel { Spacing = 16 };
            content.Children.Add(_deletionDialogMessage);
            content.Children.Add(_deletionDialogProgress);
            _deletionDialog = new ContentDialog { XamlRoot = XamlRoot, Content = content, PrimaryButtonText = "Check status" };
            _deletionDialog.PrimaryButtonClick += async (_, args) =>
            {
                args.Cancel = true;
                await ViewModel.CheckAccountDeletionCommand.ExecuteAsync(null);
            };
            _deletionDialog.SecondaryButtonClick += async (_, args) =>
            {
                args.Cancel = true;
                await ViewModel.ReauthorizeAccountDeletionCommand.ExecuteAsync(null);
            };
            _deletionDialog.Closing += (_, args) =>
            {
                // Escape must not expose account actions while deletion owns the page.
                args.Cancel = IsLoaded && ViewModel.ShowDeletionBlockingDialog;
            };
        }
        _deletionDialog!.Title = ViewModel.IsDeletionInProgress ? "Deleting account…" : "Account deletion";
        _deletionDialogMessage!.Text = ViewModel.IsDeletionInProgress
            ? "Deleting your account and cloud data. Please wait for confirmation." : ViewModel.AccountDeletionRecoveryMessage;
        _deletionDialogProgress!.IsActive = ViewModel.IsDeletionInProgress;
        _deletionDialogProgress.Visibility = ViewModel.IsDeletionInProgress ? Visibility.Visible : Visibility.Collapsed;
        _deletionDialog.IsPrimaryButtonEnabled = !ViewModel.IsDeletionInProgress && ViewModel.CheckAccountDeletionCommand.CanExecute(null);
        _deletionDialog.SecondaryButtonText = ViewModel.NeedsDeletionReauthorization ? "Continue with Apple" : string.Empty;
        _deletionDialog.IsSecondaryButtonEnabled = !ViewModel.IsDeletionInProgress;
        if (opening) _deletionDialogTask = ShowDeletionDialogAsync(_deletionDialog);
    }

    private async Task ShowDeletionDialogAsync(ContentDialog dialog)
    {
        try { await dialog.ShowAsync(); }
        finally { if (ReferenceEquals(_deletionDialog, dialog)) _deletionDialog = null; }
    }

    private async Task CloseDeletionDialogAsync()
    {
        _deletionDialog?.Hide();
        if (_deletionDialogTask is { } pending) await pending;
    }
}
