using KanbanTasker.Shared.Services;
using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using KanbanTasker.WinUI.Configuration;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed class WorkspaceDataModeService : IWorkspaceDataModeService
{
    private const string DataModeSetting = "WorkspaceDataMode";
    private readonly ISettingsService _settings;
    private readonly IConfiguration _configuration;
    private WorkspaceDataMode _currentMode;

    public WorkspaceDataModeService(ISettingsService settings, IConfiguration configuration, ClientEnvironmentOptions environment)
    {
        _settings = settings;
        _configuration = configuration;
        IsIndependentInstallation = environment.ProtocolScheme == "kanban-community" && environment.SettingsNamespace == "Community";
        IsLocalOnly = IsIndependentInstallation && !IsCloudWorkspaceEnabled();
        _currentMode = LoadInitialMode();
    }

    public event EventHandler? ModeChanged;

    public WorkspaceDataMode CurrentMode => _currentMode;

    public bool IsLocalOnly { get; }

    public bool IsIndependentInstallation { get; }

    public bool IsCloudMode => _currentMode == WorkspaceDataMode.Cloud;

    public Task SetModeAsync(WorkspaceDataMode mode)
    {
        // Persist and notify synchronously: account-owned callers invoke this
        // inside their short session-state commit before awaiting the completed task.
        if (mode == WorkspaceDataMode.Cloud && (IsLocalOnly || !IsCloudWorkspaceEnabled()))
        {
            mode = WorkspaceDataMode.Local;
        }

        if (_currentMode == mode)
        {
            return Task.CompletedTask;
        }

        _currentMode = mode;
        _settings.Set(DataModeSetting, mode.ToString());
        ModeChanged?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    public string GetSelectedWorkspaceSettingKey() =>
        IsCloudMode
            ? "WorkspaceSelection.CloudSelectedWorkspaceId"
            : "WorkspaceSelection.LocalSelectedWorkspaceId";

    private WorkspaceDataMode LoadInitialMode()
    {
        if (IsLocalOnly) return WorkspaceDataMode.Local;
        if (!IsCloudWorkspaceEnabled())
        {
            _settings.Set(DataModeSetting, WorkspaceDataMode.Local.ToString());
            return WorkspaceDataMode.Local;
        }

        var configured = _settings.Get(DataModeSetting, string.Empty);
        if (Enum.TryParse<WorkspaceDataMode>(configured, ignoreCase: true, out var persisted))
        {
            return persisted;
        }

        var configuredDefault = _configuration["WorkspaceDataModeDefault"] ?? "Local";
        var seeded = Enum.TryParse<WorkspaceDataMode>(configuredDefault, ignoreCase: true, out var parsed)
            ? parsed
            : WorkspaceDataMode.Local;
        _settings.Set(DataModeSetting, seeded.ToString());
        return seeded;
    }

    private bool IsCloudWorkspaceEnabled() =>
        _configuration.GetValue("CloudWorkspace:Enabled", true);
}
