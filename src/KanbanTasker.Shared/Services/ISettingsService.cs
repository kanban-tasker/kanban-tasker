namespace KanbanTasker.Shared.Services
{
    public interface ISettingsService
    {
        event EventHandler<string>? SettingChanged;
        T Get<T>(string key, T defaultValue);
        void Set<T>(string key, T value);
    }
}
