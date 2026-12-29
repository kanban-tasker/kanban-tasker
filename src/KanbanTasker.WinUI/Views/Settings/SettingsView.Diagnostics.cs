using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KanbanTasker.WinUI.Views;

public sealed partial class SettingsView
{
    private async void ExportDiagnostics_Click(object sender, RoutedEventArgs args) =>
        await RunDiagnosticsActionAsync(ExportDiagnosticsButton, () => Diagnostics.LocalDiagnosticsUi.ExportAsync(this));

    private async void OpenLogs_Click(object sender, RoutedEventArgs args) =>
        await RunDiagnosticsActionAsync(OpenLogsButton, Diagnostics.LocalDiagnosticsUi.OpenLogsAsync);

    private async Task RunDiagnosticsActionAsync(Button button, Func<Task<string>> action)
    {
        try
        {
            button.IsEnabled = false;
            DiagnosticsStatus.Text = await action();
        }
        catch (Exception) { /* The window may close while the optional picker/launcher is open. */ }
        finally
        {
            try { button.IsEnabled = true; } catch (Exception) { }
        }
    }
}
