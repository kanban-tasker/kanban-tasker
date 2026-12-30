using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
namespace KanbanTasker.Shared.Services;

public interface IWorkspaceDataModeService
{
    event EventHandler? ModeChanged;

    WorkspaceDataMode CurrentMode { get; }

    bool IsCloudMode { get; }

    // The current selection can be Local even when switching to a server is allowed.
    bool IsLocalOnly => false;

    bool IsIndependentInstallation => false;

    Task SetModeAsync(WorkspaceDataMode mode);

    string GetSelectedWorkspaceSettingKey();
}


