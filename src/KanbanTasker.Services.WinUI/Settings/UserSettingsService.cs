using KanbanTasker.Shared.Services;
using Newtonsoft.Json;
using System;
using Windows.Storage;

namespace KanbanTasker.Services.WinUI.Settings
{
    public sealed class UserSettingsService : ISettingsService
    {
        public event EventHandler<string>? SettingChanged;

        public T Get<T>(string key, T defaultValue)
        {
            var value = ApplicationData.Current.LocalSettings.Values[key];
            if (value == null)
            {
                return defaultValue;
            }

            if (value is string serialized && typeof(T) != typeof(string))
            {
                try
                {
                    return JsonConvert.DeserializeObject<T>(serialized) ?? defaultValue;
                }
                catch
                {
                    return defaultValue;
                }
            }

            return value is T typed ? typed : defaultValue;
        }

        public void Set<T>(string key, T value)
        {
            if (value is null)
            {
                ApplicationData.Current.LocalSettings.Values.Remove(key);
                SettingChanged?.Invoke(this, key);
                return;
            }
            ApplicationData.Current.LocalSettings.Values[key] = value is string or bool or int or double
                ? value
                : JsonConvert.SerializeObject(value);
            SettingChanged?.Invoke(this, key);
        }
    }
}
