using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Workspaces;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed class SyncController(
    IWorkspaceProvisioningService workspaceProvisioningService,
    IBillingFeatureGate billingFeatureGate) : ApiControllerBase
{
    [HttpGet("changes")]
    public async Task<IActionResult> Changes([FromQuery] DateTimeOffset? since, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Ok(new { since, changes = Array.Empty<object>(), message = "Reserved for incremental cloud sync." });
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpPost("push")]
    public async Task<IActionResult> Push(CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Accepted(new { message = "Reserved for incremental cloud sync." });
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }
}
