using System;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services.Agenda;

public sealed class AgendaChecklistSessionFactory(IBackendAvailabilityService mode,
    IBackendSessionService account, IApiAccessTokenProvider tokens, IWorkspaceSelectionService workspaces,
    KanbanApiClient api, LocalAgendaChecklistSessionFactory local, IWorkspaceDataModeService dataMode) : IAgendaChecklistSessionFactory
{
    private readonly OwnerEpoch _epoch = new(workspaces, dataMode);
    private sealed class OwnerEpoch
    {
        public long Value;
        public OwnerEpoch(IWorkspaceSelectionService workspaces, IWorkspaceDataModeService mode)
        {
            workspaces.SelectedWorkspaceChanged += (_, _) => Interlocked.Increment(ref Value);
            mode.ModeChanged += (_, _) => Interlocked.Increment(ref Value);
        }
    }
    public IAgendaChecklistSession Capture(int workspaceId, int taskId)
    {
        var cloud = mode.IsCloudMode;
        var selected = workspaces.CurrentWorkspaceId;
        var user = account.GetRememberedUser()?.Id;
        var generation = account.AuthenticationGeneration;
        var epoch = _epoch.Value;
        bool Current() => _epoch.Value == epoch && mode.IsCloudMode == cloud && workspaces.CurrentWorkspaceId == selected
            && (!cloud || user == account.GetRememberedUser()?.Id && generation == account.AuthenticationGeneration);
        var identity = $"{cloud}:{user}:{generation}:{epoch}:{selected}:{workspaceId}:{taskId}";
        if (!cloud) return local.Capture(identity, workspaceId, taskId, Current);
        return new CloudSession(identity, workspaceId, taskId, Current, account, tokens, api, user, generation);
    }

    private sealed class CloudSession(string identity, int workspaceId, int taskId, Func<bool> current,
        IBackendSessionService account, IApiAccessTokenProvider tokens, KanbanApiClient api, int? user, long generation) : IAgendaChecklistSession
    {
        public string Identity => identity;
        public int WorkspaceId => workspaceId;
        public int TaskId => taskId;
        public bool IsCurrent => current();
        private void Verify()
        {
            if (!IsCurrent || user is not int id || workspaceId <= 0 || taskId <= 0) throw new OperationCanceledException("The agenda owner changed.");
            account.CommitAccountState(id, generation, () => { });
        }
        private async Task<string> Token(CancellationToken cancellation = default)
        {
            Verify();
            var token = await tokens.GetAccessTokenAsync(cancellation);
            Verify();
            return !string.IsNullOrWhiteSpace(token) ? token : throw new UnauthorizedAccessException("Sign in to read steps.");
        }
        public async Task<PageDto<TaskStepDto>> ReadAsync(TaskWindowRead seek, int pageSize, CancellationToken cancellationToken)
        {
            var token = await Token(cancellationToken);
            var page = await api.GetTaskStepsPageAsync(workspaceId, taskId, new PageRequest { PageSize = pageSize, Cursor = seek.Cursor },
                cancellationToken, token, seek.AnchorTaskId, seek.BeforeTaskId);
            Verify();
            foreach (var step in page.Items) if (step.TaskId != taskId) throw new InvalidOperationException("The checklist belongs to another task.");
            return page;
        }
        public async Task<TaskStepDto> ReadOwnedStepAsync(int stepId)
        {
            var token = await Token();
            var step = await api.GetStepAsync(workspaceId, taskId, stepId, accountAccessToken: token);
            Verify();
            if (step.Id != stepId || step.TaskId != taskId) throw new InvalidOperationException("The checklist entry belongs to another task.");
            return step;
        }
        public async Task<TaskStepDto> SaveAsync(TaskStepDto step)
        {
            var token = await Token();
            if (step.TaskId != taskId || step.Id <= 0) throw new InvalidOperationException("Invalid checklist owner.");
            return await api.SetStepCompletionAsync(workspaceId, taskId, step.Id, step.IsComplete, accountAccessToken: token);
        }
    }
}
