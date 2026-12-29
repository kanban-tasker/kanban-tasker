using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Services;

public sealed record ClientAccountDeletionOwner(int AccountId, long AuthenticationGeneration);

public sealed record AccountDeletionRecoveryReceipt(
    int AccountId,
    string OperationId,
    string StatusReceipt,
    DateTimeOffset FirstSavedAt,
    DateTimeOffset NextCheckAt = default,
    string? State = null,
    string? FailureCode = null,
    bool AwaitingAdmission = false,
    bool ConfirmedCompletion = false,
    string[]? Warnings = null,
    string[]? WarningCodes = null);

/// <summary>Protected, backend-scoped local storage. Receipts authorize status reads only.</summary>
public interface IClientAccountDeletionReceiptStore
{
    int? LastAccountId { get; }
    AccountDeletionRecoveryReceipt? Read(int accountId);
    void Save(AccountDeletionRecoveryReceipt receipt);
    void Remove(int accountId, string operationId);
}

public interface IClientAccountDeletionService
{
    ClientAccountDeletionOwner? GetRecoveryOwner();
    bool HasSavedRecovery(ClientAccountDeletionOwner owner);
    Task<bool> IsSupportedAsync(ClientAccountDeletionOwner owner, CancellationToken cancellationToken);
    Task<AccountDeletionOperationDto?> RecoverAsync(ClientAccountDeletionOwner owner, CancellationToken cancellationToken);
    Task<AccountDeletionOperationDto> BeginAsync(ClientAccountDeletionOwner owner, AccountDeletionRequestDto request,
        CancellationToken cancellationToken);
    Task<AccountDeletionOperationDto> ReauthorizeAsync(ClientAccountDeletionOwner owner, string appleGrant,
        CancellationToken cancellationToken);
    void CompleteLocalRecovery(ClientAccountDeletionOwner owner, string operationId);
    void AcknowledgeLocalCleanup(ClientAccountDeletionOwner owner, string operationId);
}

public interface IClientAccountDeletionSessionControl
{
    Task<string> ReauthorizeDeletionAsync(ClientAccountDeletionOwner owner, CancellationToken cancellationToken);
    void CommitRecoveryState(ClientAccountDeletionOwner owner, Action commit);
    void CompleteDeletedAccount(ClientAccountDeletionOwner owner);
}
