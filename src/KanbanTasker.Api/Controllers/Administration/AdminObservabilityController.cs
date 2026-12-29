using KanbanTasker.Application.Admin;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

[Authorize(Policy = "AdminAccess")]
[Route("api/v{version:apiVersion}/admin")]
[ServiceFilter(typeof(AdminQueryExceptionFilter))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminObservabilityController(AdminObservabilityService service, AdminRecoveryReadAdapter recovery) : ApiControllerBase
{
    [HttpGet("overview")]
    public async Task<IActionResult> Overview(CancellationToken ct) => Ok(await service.OverviewAsync(ct));

    [HttpGet("audit")]
    public async Task<IActionResult> Audit([FromQuery] AdminReadFilter filter, CancellationToken ct) => Ok(await service.AuditAsync(filter, ct));

    [HttpGet("audit/{id:long}")]
    public async Task<IActionResult> AuditDetail(long id, CancellationToken ct) => Ok(await service.AuditDetailAsync(id, ct));

    [HttpGet("users/{id:int}/identities")]
    public async Task<IActionResult> Identities(int id, CancellationToken ct) => Ok(await service.IdentitiesAsync(id, ct));

    [HttpGet("users/{id:int}/usage")]
    public async Task<IActionResult> Usage(int id, CancellationToken ct) => Ok(await service.UsageAsync(id, ct));

    [HttpGet("users/{id:int}/limits")]
    public async Task<IActionResult> Limits(int id, CancellationToken ct) => Ok(await service.LimitsAsync(id, ct));

    [HttpGet("operations/{kind}")]
    public async Task<IActionResult> Operations(string kind, [FromQuery] AdminReadFilter filter, CancellationToken ct) =>
        Ok(AdminRecoveryReadAdapter.Handles(kind)
            ? await recovery.ReadAsync(kind, filter, ct)
            : await service.OperationsAsync(kind, filter, ct));

    [HttpGet("operations/deployment-activity")]
    public async Task<IActionResult> DeploymentActivity(CancellationToken ct) =>
        Ok(await service.DeploymentActivityAsync(ct));

    [HttpGet("operations/summary")]
    public async Task<IActionResult> OperationsSummary(CancellationToken ct) => Ok(await service.OperationsSummaryAsync(ct));

    [HttpGet("operations/tag-catalog")]
    public async Task<IActionResult> TagCatalog([FromQuery] AdminTagCatalogFilter filter, CancellationToken ct) =>
        Ok(await recovery.TagCatalogAsync(filter, ct));

    [HttpGet("operations/list-item-tags")]
    public async Task<IActionResult> ListItemTags([FromQuery] AdminListItemTagProjectionFilter filter, CancellationToken ct) =>
        Ok(await recovery.ListItemTagProjectionAsync(filter, ct));

    [HttpGet("operations/{kind}/{id}")]
    public async Task<IActionResult> Operation(string kind, string id, CancellationToken ct) => Ok(await service.OperationAsync(kind, id, ct));
}
