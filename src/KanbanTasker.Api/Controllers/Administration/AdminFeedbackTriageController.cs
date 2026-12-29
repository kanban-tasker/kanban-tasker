using KanbanTasker.Application.Admin;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

[Authorize(Policy = "AdminAccess")]
[Route("api/v{version:apiVersion}/admin/feedback")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ServiceFilter(typeof(AdminQueryExceptionFilter))]
public sealed class AdminFeedbackTriageController(AdminFeedbackTriageService service) : ApiControllerBase
{
    [HttpGet("{id:long}/triage")]
    public async Task<IActionResult> Get(long id, CancellationToken ct) =>
        Ok(await service.GetAsync(id, ct));

    [HttpPatch("{id:long}/triage")]
    public async Task<IActionResult> Update(long id, UpdateAdminFeedbackTriageDto request, CancellationToken ct) =>
        Ok(await service.UpdateAsync(id, request, ct));
}
