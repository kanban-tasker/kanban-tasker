using System;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

public enum AppAppearance { System, Light, Dark }

public sealed class AppearancePreferences(ISettingsService settings)
{
    public const string SettingKey = "Appearance";

    public AppAppearance Read() => settings.Get(SettingKey, nameof(AppAppearance.System)) switch
    {
        nameof(AppAppearance.Light) => AppAppearance.Light,
        nameof(AppAppearance.Dark) => AppAppearance.Dark,
        _ => AppAppearance.System
    };

    public void Write(AppAppearance appearance)
    {
        if (!Enum.IsDefined(appearance)) throw new ArgumentOutOfRangeException(nameof(appearance));
        if (Read() != appearance) settings.Set(SettingKey, appearance.ToString());
    }
}
