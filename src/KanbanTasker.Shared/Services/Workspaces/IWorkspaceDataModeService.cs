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

    Task SetModeAsync(WorkspaceDataMode mode);

    string GetSelectedWorkspaceSettingKey();
}


