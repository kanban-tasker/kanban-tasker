using KanbanTasker.Application.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

[Authorize(Policy = "AdminAccess")]
[Route("api/v{version:apiVersion}/admin/system")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ServiceFilter(typeof(AdminQueryExceptionFilter))]
public sealed class AdminSystemController(AdminSystemStatusService service) : ApiControllerBase
{
    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken ct) => Ok(await service.GetAsync(ct));
}
