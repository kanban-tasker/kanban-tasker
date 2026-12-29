namespace KanbanTasker.Application.Billing;

public enum BillingMutationOutcome { Executing, Succeeded, Rejected, NotAdmitted, Uncertain }
public interface IBillingMutationRecoveryGateway
{
    Task<BillingMutationOutcome> ReconcileAsync(int accountId, Guid identity, string kind, CancellationToken cancellationToken);
}
