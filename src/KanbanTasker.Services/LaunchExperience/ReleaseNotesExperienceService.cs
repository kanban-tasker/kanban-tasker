using KanbanTasker.Shared.Services;

namespace KanbanTasker.Services.LaunchExperience;

public sealed class ReleaseNotesExperienceService(ISettingsService settings)
{
    public const string LastAcknowledgedVersionKey = "LaunchExperience.LastAcknowledgedReleaseVersion";
    private readonly object _gate = new();
    private bool _automaticSuppressed;
    private CancellationTokenSource? _activePrompt;

    public void InitializeLaunch(Version installedVersion, bool isFreshInstallation)
    {
        if (isFreshInstallation)
            Acknowledge(new Version(installedVersion.Major, installedVersion.Minor, installedVersion.Build, 0));
    }

    public void DeferForNavigation()
    {
        lock (_gate)
        {
            _automaticSuppressed = true;
            // The presenter callback only queues Hide on the UI thread.
            _activePrompt?.Cancel();
        }
    }

    public async Task<bool> ShowAsync(AppReleaseNotes release, bool automatically,
        Func<CancellationToken, Task<bool>> showDialog)
    {
        CancellationTokenSource cancellation;
        lock (_gate)
        {
            if (_activePrompt is not null || (automatically && (_automaticSuppressed || !IsPending(release.Version))))
                return false;
            cancellation = new CancellationTokenSource();
            _activePrompt = cancellation;
        }

        try
        {
            var acknowledged = await showDialog(cancellation.Token);
            lock (_gate)
            {
                if (!acknowledged || cancellation.IsCancellationRequested) return false;
                Acknowledge(release.Version);
                return true;
            }
        }
        finally
        {
            lock (_gate) _activePrompt = null;
            cancellation.Dispose();
        }
    }

    public bool IsPending(Version version) => !Version.TryParse(
        settings.Get(LastAcknowledgedVersionKey, string.Empty), out var acknowledged) || version > acknowledged;

    private void Acknowledge(Version version)
    {
        if (IsPending(version)) settings.Set(LastAcknowledgedVersionKey, version.ToString());
    }
}
