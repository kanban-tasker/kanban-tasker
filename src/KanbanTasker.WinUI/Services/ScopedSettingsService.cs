using KanbanTasker.Shared.Services;
using System;

namespace KanbanTasker.WinUI.Services;

public sealed class ScopedSettingsService : ISettingsService
{
    private readonly ISettingsService _inner;
    private readonly Configuration.ClientEnvironmentOptions _environment;

    public ScopedSettingsService(
        ISettingsService inner,
        Configuration.ClientEnvironmentOptions environment)
    {
        _inner = inner;
        _environment = environment;
        _inner.SettingChanged += InnerSettingChanged;
    }

    public event EventHandler<string>? SettingChanged;

    public T Get<T>(string key, T defaultValue) => _inner.Get(Scope(key), defaultValue);

    public void Set<T>(string key, T value) => _inner.Set(Scope(key), value);

    private string Scope(string key) => $"{_environment.SettingsPrefix}{key}";

    private void InnerSettingChanged(object? sender, string key)
    {
        if (string.IsNullOrEmpty(_environment.SettingsPrefix))
        {
            SettingChanged?.Invoke(this, key);
            return;
        }

        if (key.StartsWith(_environment.SettingsPrefix, StringComparison.Ordinal))
        {
            SettingChanged?.Invoke(this, key[_environment.SettingsPrefix.Length..]);
        }
    }
}
