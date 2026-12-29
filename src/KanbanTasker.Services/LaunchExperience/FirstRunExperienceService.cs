using KanbanTasker.Shared.Services;

namespace KanbanTasker.Services.LaunchExperience;

public sealed class FirstRunExperienceService(ISettingsService settings)
{
    public const string WelcomeCompletedSettingKey = "LaunchExperience.WelcomeCompleted";

    // Windows Community Toolkit SystemInformation wrote these exact keys in the UWP app.
    private const string LegacyFirstRunSettingKey = "IsFirstRun";
    private const string LegacyCurrentVersionSettingKey = "currentVersion";
    private const string LegacyMigrationCompletedSettingKey = "LegacyMigrationCompleted";
    private const string LegacyMigrationSkippedSettingKey = "LegacyMigrationSkipped";

    public bool ShouldShowWelcome(bool hasImportableLegacyDatabase)
    {
        if (settings.Get(WelcomeCompletedSettingKey, false))
        {
            return false;
        }

        if (HasExistingInstallationEvidence(hasImportableLegacyDatabase))
        {
            MarkWelcomeCompleted();
            return false;
        }

        return true;
    }

    public void MarkWelcomeCompleted()
    {
        if (!settings.Get(WelcomeCompletedSettingKey, false))
        {
            settings.Set(WelcomeCompletedSettingKey, true);
        }
    }

    private bool HasExistingInstallationEvidence(bool hasImportableLegacyDatabase) =>
        hasImportableLegacyDatabase
        || settings.Get(LegacyFirstRunSettingKey, false)
        || !string.IsNullOrWhiteSpace(settings.Get(LegacyCurrentVersionSettingKey, string.Empty))
        || settings.Get(LegacyMigrationCompletedSettingKey, false)
        || settings.Get(LegacyMigrationSkippedSettingKey, false);
}
