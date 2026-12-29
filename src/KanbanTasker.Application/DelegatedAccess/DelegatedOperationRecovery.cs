using KanbanTasker.Application.Workspaces;

namespace KanbanTasker.Application.DelegatedAccess;

public sealed record DelegatedOperationStatus(string Status, int? TaskId, string? Version);

public interface IDelegatedOperationStatusReader
{
    Task<DelegatedOperationStatus> ReadAsync(int profileId, string grantId, int workspaceId,
        string operation, string operationKey, CancellationToken cancellationToken);
}

public sealed class DelegatedOperationRecovery(
    DelegatedAuthorizationService authorization,
    IWorkspaceAccessService workspaceAccess,
    IDelegatedOperationStatusReader reader)
{
    public async Task<DelegatedOperationStatus> ReadAsync(DelegatedExecutionContext context, int workspaceId,
        string operation, string operationKey, CancellationToken cancellationToken)
    {
        DelegatedTaskCommandValidation.ValidateOperationKey(operationKey);
        var scope = operation switch
        {
            "create_task" => DelegatedScopes.CreateTask,
            "update_task" or "complete_task" => DelegatedScopes.UpdateTask,
            "move_task" => DelegatedScopes.MoveTask,
            _ => throw new DelegatedRequestException()
        };
        await authorization.AuthorizeAsync(context, scope, workspaceId, cancellationToken);
        var session = await workspaceAccess.GetWorkspaceAsync(workspaceId, cancellationToken);
        if (session.UserProfileId != context.UserProfileId || session.WorkspaceId != workspaceId)
        {
            throw new DelegatedAccessDeniedException();
        }

        return await reader.ReadAsync(context.UserProfileId, context.GrantId, workspaceId,
            operation, operationKey, cancellationToken);
    }
}
