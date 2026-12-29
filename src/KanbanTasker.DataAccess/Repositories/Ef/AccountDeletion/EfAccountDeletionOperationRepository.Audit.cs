using System.Text.Json;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfAccountDeletionOperationRepository
{
    private static void AddAcceptanceAudit(KanbanDbContext db, AccountDeletionOperationEntity operation,
        AccountDeletionAuditContext? context)
    {
        // Acceptance and its audit commit together. Joining an existing operation never adds a second event.
        db.AccountSecurityEvents.Add(new AccountSecurityEventEntity
        {
            UserProfileId = operation.UserProfileId,
            EventType = "account_deletion_requested",
            Result = "success",
            Provider = "kanban",
            OccurredAt = operation.CreatedAt,
            CorrelationId = $"{operation.BillingRequestId}:requested",
            ClientKind = Bound(context?.ClientKind, 40),
            DeviceName = Bound(context?.DeviceName, 160),
            IpAddressHash = Bound(context?.IpAddressHash, 128),
            UserAgentHash = Bound(context?.UserAgentHash, 128),
            MetadataJson = JsonSerializer.Serialize(new
            {
                reason = "durable_deletion_accepted",
                workflowVersion = operation.WorkflowVersion,
                awaitingReceipt = operation.Status == "awaiting_receipt"
            })
        });
    }

    private static string Bound(string? value, int maximumLength)
    {
        var normalized = value?.Trim() ?? string.Empty;
        return normalized[..Math.Min(normalized.Length, maximumLength)];
    }
}
