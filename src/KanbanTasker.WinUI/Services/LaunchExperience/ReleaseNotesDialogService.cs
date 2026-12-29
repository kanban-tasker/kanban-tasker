using KanbanTasker.Services.LaunchExperience;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Views;
using Microsoft.UI.Xaml;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel;

namespace KanbanTasker.WinUI.Services.LaunchExperience;

public sealed class ReleaseNotesDialogService(ReleaseNotesExperienceService experience, ILoggerService logger)
{
    private readonly Lazy<ReleaseNotesCatalog> _catalog = new(() =>
    {
        using var stream = typeof(ReleaseNotesDialogService).Assembly.GetManifestResourceStream(
            "KanbanTasker.WinUI.ReleaseNotes.json") ?? throw new InvalidDataException("Bundled release notes are missing.");
        return ReleaseNotesCatalog.Load(stream);
    });

    public Version InstalledVersion
    {
        get
        {
            var version = Package.Current.Id.Version;
            return new Version(version.Major, version.Minor, version.Build, version.Revision);
        }
    }

    public async Task ShowAsync(XamlRoot root, bool automatically)
    {
        try
        {
            var notes = _catalog.Value.ForDisplay(InstalledVersion, includeHistory: !automatically);
            if (notes is null) return;
            await experience.ShowAsync(notes.Current, automatically, token => ShowDialogAsync(root, notes, token));
        }
        catch (Exception ex)
        {
            // No acknowledgement on failure; retry on a later normal launch.
            logger.Warn($"Release notes could not be shown. {ex.GetType().Name}");
        }
    }

    private static async Task<bool> ShowDialogAsync(XamlRoot root, ReleaseNotesDisplay notes, CancellationToken token)
    {
        if (token.IsCancellationRequested) return false;
        var dialog = new WhatsNewDialog(notes) { XamlRoot = root };
        dialog.SetAvailableSize(root.Size);
        void Resize(XamlRoot sender, XamlRootChangedEventArgs args) => dialog.SetAvailableSize(sender.Size);
        root.Changed += Resize;
        var dispatcher = dialog.DispatcherQueue;
        var showing = false;
        dialog.Closed += (_, _) => showing = false;
        using var registration = token.Register(() => dispatcher.TryEnqueueObserved(() =>
        {
            if (showing) dialog.Hide();
        }));
        try
        {
            if (token.IsCancellationRequested) return false;
            showing = true;
            await dialog.ShowAsync();
            return !token.IsCancellationRequested;
        }
        finally
        {
            showing = false;
            root.Changed -= Resize;
        }
    }
}
