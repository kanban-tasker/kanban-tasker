using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Api.Client;

public sealed class RemoteWorkspaceServices(KanbanApiClient apiClient, string? accountAccessToken = null) : IWorkspaceServices
{
    public RemoteWorkspaceServices ForAccount(string accessToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accessToken);
        return new(apiClient, accessToken);
    }
    public List<WorkspaceDto> GetWorkspaces() => apiClient.GetWorkspacesAsync(accountAccessToken: accountAccessToken).GetCloudResult().ToList();

    public List<WorkspaceDto> GetWorkspaces(bool includeArchived) =>
        apiClient.GetWorkspacesAsync(includeArchived: includeArchived, accountAccessToken: accountAccessToken).GetCloudResult().ToList();

    public WorkspaceDto? GetWorkspace(int workspaceId) => apiClient.GetWorkspaceAsync(workspaceId, accountAccessToken: accountAccessToken).GetCloudResult();

    public RowOpResult<WorkspaceDto> SaveWorkspace(WorkspaceDto workspace)
        => RemoteCloudExceptionMapper.ExecuteMutation(
            () => apiClient.SaveWorkspaceAsync(workspace, accountAccessToken: accountAccessToken).GetAwaiter().GetResult());

    public RowOpResult ArchiveWorkspace(int workspaceId)
    {
        apiClient.ArchiveWorkspaceAsync(workspaceId, accountAccessToken: accountAccessToken).WaitCloud();
        return new RowOpResult { Success = true };
    }

    public RowOpResult<WorkspaceDto> RestoreWorkspace(int workspaceId)
        => RemoteCloudExceptionMapper.ExecuteMutation(
            () => apiClient.RestoreWorkspaceAsync(workspaceId, accountAccessToken: accountAccessToken).GetAwaiter().GetResult());

    public RowOpResult<WorkspaceDeletionImpactDto> GetWorkspaceDeletionImpact(int workspaceId)
        => RemoteCloudExceptionMapper.ExecuteMutation(
            () => apiClient.GetWorkspaceDeletionImpactAsync(workspaceId, accountAccessToken: accountAccessToken).GetAwaiter().GetResult());

    public RowOpResult DeleteWorkspacePermanently(int workspaceId)
    {
        try
        {
            apiClient.DeleteWorkspaceAsync(workspaceId, accountAccessToken: accountAccessToken).WaitCloud();
            return new RowOpResult { Success = true };
        }
        catch (KanbanApiException exception)
        {
            return new RowOpResult
            {
                Success = false,
                ErrorCode = exception.Code,
                ErrorMessage = exception.Message
            };
        }
    }
}
