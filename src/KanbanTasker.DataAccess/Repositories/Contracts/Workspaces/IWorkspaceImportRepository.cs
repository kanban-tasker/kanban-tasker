using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public sealed record WorkspaceImportIdentity(string Provider, string SubjectId, string DisplayName, string Email, int? UserProfileId);
public sealed record WorkspaceImportKey(Guid OperationId, string RequestHash);
public sealed record WorkspaceImportUsage(int Workspaces, int Boards, int Tasks, int Lists, int ListItems, bool ReusesWorkspace);

public sealed class WorkspaceImportConflictException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public interface IWorkspaceImportRepository
{
    Task<IReadOnlyList<WorkspaceImportAttachmentDto>> GetCountedAttachmentRetriesAsync(int userProfileId,
        IReadOnlyList<string> uploadIds, CancellationToken cancellationToken);
    Task<WorkspaceImportCapacityDto> GetCapacityAsync(int userProfileId, CancellationToken cancellationToken);
    Task<int> ResolveProfileAsync(WorkspaceImportIdentity identity, CancellationToken cancellationToken);
    Task<WorkspaceImportResponseDto> ImportAsync(int userProfileId, WorkspaceImportRequestDto request,
        WorkspaceImportKey? operation, Func<WorkspaceImportUsage, CancellationToken, Task> ensureAllowed,
        CancellationToken cancellationToken);
    Task<WorkspaceImportOperationResponseDto?> FindOperationAsync(int userProfileId, Guid operationId, CancellationToken cancellationToken);
}
