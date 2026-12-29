namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class AiAssistantViewModel
{
    private long _taskNavigationGeneration;

    private async Task<int?> ReadResultBoardIdAsync(int workspaceId, int taskId, string token, KoraRequestOwner owner)
    {
        var capabilities = await _apiClient.GetPagingCapabilitiesAsync(accountAccessToken: token);
        VerifyRequestOwner(owner);
        if (capabilities is null)
        {
            var legacy = await _apiClient.GetTaskAsync(workspaceId, taskId, accountAccessToken: token);
            VerifyRequestOwner(owner);
            return legacy?.BoardId;
        }

        if (capabilities.Version != 1 || !capabilities.Collections.Contains("task-metadata"))
            throw new InvalidOperationException("This server does not support bounded task navigation.");

        var task = await _apiClient.GetTaskMetadataAsync(workspaceId, taskId, accountAccessToken: token);
        VerifyRequestOwner(owner);
        if (task.Id != taskId || task.BoardId <= 0)
            throw new InvalidDataException("The task navigation response is invalid.");
        return task.BoardId;
    }
}
