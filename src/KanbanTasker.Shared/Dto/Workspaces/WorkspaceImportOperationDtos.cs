namespace KanbanTasker.Shared.Dto;

public sealed record WorkspaceImportCapacityDto(int Workspaces, int Boards, int Tasks, int Lists, int ListItems, int ReusableWorkspaces);

public sealed record WorkspaceImportAttachmentDto(string ClientUploadId, string FileName, string ContentType, long SizeBytes, string Sha256);
public sealed record WorkspaceImportAttachmentsRequestDto(IReadOnlyList<WorkspaceImportAttachmentDto> Attachments);
public sealed record WorkspaceImportAttachmentsCapacityDto(long AdditionalBytes, long AvailableBytes);

public sealed record WorkspaceImportOperationRequestDto(Guid OperationId, WorkspaceImportRequestDto Payload);

public sealed record WorkspaceImportOperationResponseDto(
    Guid OperationId,
    string RequestHash,
    WorkspaceImportResponseDto Result);
