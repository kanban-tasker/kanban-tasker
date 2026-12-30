namespace KanbanTasker.Shared.Dto;

public sealed record WorkspaceImportCapacityDto(int Workspaces, int Boards, int Tasks, int Lists, int ListItems, int ReusableWorkspaces);

public sealed record WorkspaceImportAttachmentDto(string ClientUploadId, string FileName, string ContentType, long SizeBytes, string Sha256);
public sealed record WorkspaceImportAttachmentsRequestDto(IReadOnlyList<WorkspaceImportAttachmentDto> Attachments)
{
    // Advisory only. Earlier batches have not been reserved yet. Omit for old single-batch callers.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long PriorUnreservedBytes { get; init; }
}
public sealed record WorkspaceImportAttachmentsCapacityDto(long AdditionalBytes, long AvailableBytes);

public sealed record WorkspaceImportOperationRequestDto(Guid OperationId, WorkspaceImportRequestDto Payload);

public sealed record WorkspaceImportOperationResponseDto(
    Guid OperationId,
    string RequestHash,
    WorkspaceImportResponseDto Result);
