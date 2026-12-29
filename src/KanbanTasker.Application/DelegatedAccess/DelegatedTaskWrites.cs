using KanbanTasker.Application.Kanban;

namespace KanbanTasker.Application.DelegatedAccess;

public interface IDelegatedWriteAdmission
{
    Task<IAsyncDisposable> EnterTransactionAsync(CancellationToken token);
    Task AuthorizeAsync(DelegatedExecutionContext context, string scope, int workspaceId,
        CancellationToken cancellationToken);
}

public sealed class DelegatedTaskWrites(
    TaskSaveWorkflow workflow,
    IDelegatedTaskMutations mutations,
    IDelegatedWriteAdmission admission)
{
    public async Task<DelegatedTaskWriteResult> SaveAsync(DelegatedExecutionContext context, int workspaceId,
        DelegatedTaskCommand command, CancellationToken cancellationToken)
    {
        command = DelegatedTaskCommandValidation.Normalize(command);
        await admission.AuthorizeAsync(context, command.Scope, workspaceId, cancellationToken);

        return await workflow.SaveDelegatedAsync(context, workspaceId, command, mutations, cancellationToken);
    }
}
