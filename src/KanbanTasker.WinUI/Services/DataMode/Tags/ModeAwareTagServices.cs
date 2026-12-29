using KanbanTasker.Shared.Services;
using KanbanTasker.Presentation.Services;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Api.Client;
using KanbanTasker.DataAccess.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed class ModeAwareTagServices(
    EfTagServices local,
    RemoteTagServices cloud,
    IWorkspaceDataModeService dataMode) : ITagServices, IClientLocalTagScopeFactory
{
    public ITagServices CaptureLocalWorkspace(int workspaceId) => !dataMode.IsCloudMode
        ? local.ForWorkspace(workspaceId)
        : throw new OperationCanceledException("The local tag context changed.");

    private ITagServices Current => dataMode.IsCloudMode ? cloud : local;

    public IReadOnlyList<TaskTagDto> GetTags() => Current.GetTags();
    public RowOpResult<TaskTagDto> SaveTag(TaskTagDto tag) => Current.SaveTag(tag);
    public RowOpResult DeleteTag(int id, bool removeFromTasks) => Current.DeleteTag(id, removeFromTasks);
    public IReadOnlyList<TaskTagDto> UpsertTagNames(IEnumerable<string> names) => Current.UpsertTagNames(names);
}
