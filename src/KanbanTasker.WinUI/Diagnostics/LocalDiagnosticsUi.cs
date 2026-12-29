using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using KanbanTasker.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Microsoft.Windows.Storage.Pickers;

namespace KanbanTasker.WinUI.Diagnostics;

// Review a closed-schema file, then explicitly save it locally. Nothing is uploaded.
internal static class LocalDiagnosticsUi
{
    private static bool busy;

    internal static async Task<bool> ShowPendingAsync(FrameworkElement root)
    {
        try
        {
            var store = DesktopDiagnostics.Store;
            if (store is null) return false;
            var pending = await Task.Run(store.Pending);
            if (pending.Length == 0) return false;
            await ShowPreviousFaultAsync(root, pending[0]);
            return true;
        }
        catch (Exception) { return false; }
    }

    internal static async Task ShowPreviousFaultAsync(FrameworkElement root, ReportRecord report)
    {
        if (busy) return;
        busy = true;
        try
        {
            var store = DesktopDiagnostics.Store;
            if (store is null || !await Task.Run(() => store.MarkPromptPresented(report.Report.ReportId))) return;
            var dialog = new ContentDialog
            {
                XamlRoot = root.XamlRoot, RequestedTheme = root.ActualTheme,
                Title = "An error was recorded before Kanban closed",
                Content = "You can review a technical report and save a file to share with support. Nothing is sent automatically. You can also export diagnostics later from Settings.",
                PrimaryButtonText = "Review report", CloseButtonText = "Not now",
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                await ReviewAndSaveAsync(root, [report.Report]);

        }
        catch (Exception)
        {
            // Optional diagnostics may fail silently at startup; never replace one error with another prompt.

        }
        finally { busy = false; }
    }

    internal static async Task<string> ExportAsync(FrameworkElement root)
    {
        if (busy) return "Finish the open diagnostics dialog first.";
        busy = true;
        try
        {
            var store = DesktopDiagnostics.Store;
            if (store is null) return "Diagnostics are unavailable. You can still use Kanban and open the logs folder.";
            var reports = await Task.Run(store.RecentManagedFaults);
            return await ReviewAndSaveAsync(root, reports);
        }
        catch (Exception) { return "Diagnostics could not be saved. You can continue using Kanban and try again later."; }
        finally { busy = false; }
    }

    private static async Task<string> ReviewAndSaveAsync(FrameworkElement root, CrashReport[] reports)
    {
        var version = Windows.ApplicationModel.Package.Current.Id.Version;
        var json = LocalDiagnosticsExport.Create($"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}", reports);
        var preview = new TextBox
        {
            AcceptsReturn = true, Text = json, IsReadOnly = true, Height = 220, TextWrapping = TextWrapping.Wrap,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas")
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(preview, "Exact contents of the diagnostics file");
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock
        {
            Text = $"Includes app, Windows and runtime versions, plus {reports.Length} recent error report(s) with technical stack identifiers. No task content, account details, exception messages, general logs or memory dumps are attached. Nothing is sent automatically.",
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(preview);
        var dialog = new ContentDialog
        {
            XamlRoot = root.XamlRoot, RequestedTheme = root.ActualTheme, Title = "Review diagnostics",
            Content = content, PrimaryButtonText = "Save file", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return "Export canceled. Nothing was sent.";
        if (App.MainWindow is null) return "The app window is unavailable. Please try again.";
        var picker = new FileSavePicker(App.MainWindow.AppWindow.Id)
        {
            SuggestedStartLocation = PickerLocationId.Downloads,
            SuggestedFileName = "Kanban-diagnostics-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"),
            DefaultFileExtension = ".json"
        };
        picker.FileTypeChoices.Add("Diagnostics JSON", new List<string> { ".json" });
        var file = await picker.PickSaveFileAsync();
        if (file is null) return "Export canceled. Nothing was sent.";
        await File.WriteAllTextAsync(file.Path, json);
        return "Diagnostics saved. Nothing was sent; share the file with support only if you choose.";
    }

    internal static async Task<string> OpenLogsAsync()
    {
        try
        {
            var folder = await ApplicationData.Current.LocalFolder.GetFolderAsync("logs");
            return await Windows.System.Launcher.LaunchFolderAsync(folder)
                ? "Logs opened. Review their contents before sharing; general logs may contain personal information."
                : "Windows could not open the logs folder. Please try again later.";
        }
        catch (Exception) { return "The logs folder is not available yet. You can continue using Kanban."; }
    }
}
