namespace KanbanTasker.Shared.Dto;

/// <summary>New deletion workflow contract. The receipt reads only this operation, even after its session is removed.</summary>
public sealed record AccountDeletionOperationDto(
    string State,
    bool Deleted,
    string? FailureCode,
    int RetryAfterSeconds,
    string? StatusReceipt,
    string? OperationId = null,
    IReadOnlyList<string>? Warnings = null,
    IReadOnlyList<string>? WarningCodes = null);

public sealed record AccountDeletionStatusRequestDto(string? StatusReceipt = null);

public sealed record AccountDeletionResumeRequestDto(
    string? AppleReauthorizationGrant = null,
    string? AppleAuthorizationCode = null,
    string? AppleAuthorizationCodeClient = null);
