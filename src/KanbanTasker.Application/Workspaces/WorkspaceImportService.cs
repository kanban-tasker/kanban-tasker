using KanbanTasker.Application.Identity;
using KanbanTasker.Application.Billing;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;

namespace KanbanTasker.Application.Workspaces;

public sealed class WorkspaceImportService(
    IWorkspaceImportRepository repository,
    ICurrentUserAccessor currentUserAccessor,
    IBillingFeatureGate billingFeatureGate) : IWorkspaceImportService
{
    public async Task<WorkspaceImportCapacityDto> GetCapacityAsync(CancellationToken cancellationToken = default) =>
        await repository.GetCapacityAsync(await ResolveProfileAsync(cancellationToken), cancellationToken);

    public async Task<WorkspaceImportResponseDto> ImportAsync(WorkspaceImportRequestDto request, CancellationToken cancellationToken = default)
    {
        Validate(request);
        var userId = await ResolveProfileAsync(cancellationToken);
        return await repository.ImportAsync(userId, request, null,
            (usage, token) => EnsureImportAllowedAsync(userId, request, usage, token), cancellationToken);
    }

    public async Task<WorkspaceImportOperationResponseDto> ImportOperationAsync(
        WorkspaceImportOperationRequestDto operation, CancellationToken cancellationToken = default)
    {
        if (operation is null || operation.OperationId == Guid.Empty)
            throw new WorkspaceException(WorkspaceException.ImportInvalid, "An upload operation ID is required.");
        Validate(operation.Payload);
        WorkspaceImportGraphValidator.Validate(operation.Payload);
        if (WorkspaceImportFieldValidator.GetError(operation.Payload) is { } fieldError)
            throw new WorkspaceException(WorkspaceException.ImportInvalid, fieldError);
        var userId = await ResolveProfileAsync(cancellationToken);
        var hash = WorkspaceImportRequestFingerprint.Compute(operation.Payload);
        var result = await TranslateConflictAsync(() => repository.ImportAsync(userId, operation.Payload, new WorkspaceImportKey(operation.OperationId, hash),
            (usage, token) => EnsureImportAllowedAsync(userId, operation.Payload, usage, token), cancellationToken));
        return new WorkspaceImportOperationResponseDto(operation.OperationId, hash, result);
    }

    public async Task<WorkspaceImportOperationResponseDto?> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default)
    {
        var userId = await ResolveProfileAsync(cancellationToken);
        return await TranslateConflictAsync(() => repository.FindOperationAsync(userId, operationId, cancellationToken));
    }

    private static async Task<T> TranslateConflictAsync<T>(Func<Task<T>> action)
    {
        try { return await action(); }
        catch (WorkspaceImportConflictException ex) { throw new WorkspaceException(ex.Code, ex.Message); }
    }

    private Task<int> ResolveProfileAsync(CancellationToken cancellationToken)
    {
        var user = currentUserAccessor.GetCurrentUser();
        return repository.ResolveProfileAsync(new WorkspaceImportIdentity(user.Provider, user.SubjectId, user.DisplayName, user.Email, user.UserProfileId), cancellationToken);
    }

    private static void Validate(WorkspaceImportRequestDto request)
    {
        if (request?.Workspace is null || string.IsNullOrWhiteSpace(request.Workspace.Name))
            throw new WorkspaceException(WorkspaceException.NameRequired, "Workspace name is required.");
        if (request.SchemaVersion != 1)
            throw new WorkspaceException(WorkspaceException.ImportInvalid, "This workspace export version is not supported.");
        if (request.Boards is null || request.Boards.Any(board => board is null))
            throw new WorkspaceException(WorkspaceException.ImportInvalid, "The workspace board data is missing.");
        foreach (var board in request.Boards)
        {
            var input = BoardInputPolicy.ValidateImport(board.Name, board.Notes);
            if (!input.IsValid)
                throw new WorkspaceException(WorkspaceException.ImportInvalid, $"Board {board.Id} could not be imported. {input.ErrorMessage}");
        }
    }

    private async Task EnsureImportAllowedAsync(int userProfileId, WorkspaceImportRequestDto request,
        WorkspaceImportUsage usage, CancellationToken cancellationToken)
    {
        var workspaceIsActive = request.Workspace.ArchivedAt == null;
        var incomingWorkspaceCount = workspaceIsActive && !usage.ReusesWorkspace ? 1 : 0;
        var incomingActiveBoards = workspaceIsActive
            ? request.Boards.Where(board => board.ArchivedAt == null).ToList()
            : [];
        var incomingActiveBoardIds = incomingActiveBoards.Select(board => board.Id).ToHashSet();
        var incomingBoardCount = incomingActiveBoards.Count;
        var incomingTaskCount = workspaceIsActive
            ? request.Tasks.Count(task =>
                !task.IsArchived &&
                task.ArchivedAt == null &&
                incomingActiveBoardIds.Contains(task.BoardId))
            : 0;
        var incomingActiveLists = workspaceIsActive
            ? request.Lists.Where(list => list.ArchivedAt == null).ToList()
            : [];
        var incomingActiveListIds = incomingActiveLists.Select(list => list.Id).ToHashSet();
        var incomingListCount = incomingActiveLists.Count;
        var incomingListItemCount = workspaceIsActive
            ? request.ListItems.Count(item =>
                item.ArchivedAt == null &&
                incomingActiveListIds.Contains(item.ListId))
            : 0;
        await billingFeatureGate.EnsureWorkspaceImportAllowedAsync(
            userProfileId.ToString(),
            usage.Workspaces,
            usage.Boards,
            usage.Tasks,
            usage.Lists,
            usage.ListItems,
            incomingWorkspaceCount,
            incomingBoardCount,
            incomingTaskCount,
            incomingListCount,
            incomingListItemCount,
            request.AttachmentCount,
            cancellationToken);
    }


}
