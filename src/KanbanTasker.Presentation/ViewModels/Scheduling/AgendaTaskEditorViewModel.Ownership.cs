using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class AgendaTaskEditorViewModel
{
    private readonly IBackendSessionService? _editorSession;
    private readonly IApiAccessTokenProvider? _editorTokens;
    private bool _detailsLoaded;
    private EditorOwner? _editorOwner;

    private sealed record EditorOwner(bool Cloud, int? SelectedWorkspaceId, ClientBillingAccountContext Account);

    private EditorOwner CaptureEditorOwner() => new(_backendAvailabilityService.IsCloudMode,
        _workspaceSelectionService.CurrentWorkspaceId,
        new(_editorSession?.GetRememberedUser()?.Id, _editorSession?.AuthenticationGeneration ?? -1));

    private void VerifyEditorOwner()
    {
        var owner = _editorOwner ?? throw new OperationCanceledException("Reopen the task before editing.");
        VerifyEditorOwner(owner, _loadVersion);
    }

    private void VerifyEditorOwner(EditorOwner owner, int version)
    {
        if (version != _loadVersion || !ReferenceEquals(owner, _editorOwner))
            throw new OperationCanceledException("The selected task changed.");
        if (_backendAvailabilityService.IsCloudMode != owner.Cloud
            || _workspaceSelectionService.CurrentWorkspaceId != owner.SelectedWorkspaceId)
            throw new OperationCanceledException("The workspace changed. Reopen the task before editing.");
        if (!owner.Cloud) return;
        if (_editorSession is null || owner.Account.AccountId is not int accountId)
            throw new OperationCanceledException("Sign in before editing this task.");
        _editorSession.CommitAccountState(accountId, owner.Account.AuthenticationGeneration, () => { });
    }

    private async Task<string> GetEditorTokenAsync(EditorOwner owner, int version)
    {
        VerifyEditorOwner(owner, version);
        var token = _editorTokens is null ? null : await _editorTokens.GetAccessTokenAsync();
        VerifyEditorOwner(owner, version);
        return !string.IsNullOrWhiteSpace(token) ? token : throw new UnauthorizedAccessException("Sign in before editing this task.");
    }

    private async Task<TaskDto> ReadEditableTaskAsync(int workspaceId, int taskId, string token, EditorOwner owner, int version)
    {
        var capabilities = await _apiClient.GetPagingCapabilitiesAsync(accountAccessToken: token);
        VerifyEditorOwner(owner, version);
        if (capabilities is null)
            return await _apiClient.GetTaskAsync(workspaceId, taskId, accountAccessToken: token)
                ?? throw new InvalidDataException("The task no longer exists.");
        if (capabilities.Version != 1 || !capabilities.Collections.Contains("task-metadata"))
            throw new InvalidOperationException("This backend does not support complete task metadata.");
        var task = await _apiClient.GetTaskMetadataAsync(workspaceId, taskId, accountAccessToken: token);
        if (task.Id != taskId) throw new InvalidDataException("The task details do not match the selected task.");
        return Models.EditableTaskMetadata.ToTask(task);
    }
}
