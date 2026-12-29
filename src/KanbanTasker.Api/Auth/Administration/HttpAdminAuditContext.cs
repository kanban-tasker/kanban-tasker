using System.Security.Claims;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Auth;

public sealed class HttpAdminAuditContext(IHttpContextAccessor accessor) : IAdminAuditContext
{
    public AdminActorDto? Current
    {
        get
        {
            var http = accessor.HttpContext;
            if (http?.User.Identity?.IsAuthenticated != true ||
                !AdminEndpoint.IsAdministrative(http))
            {
                return null;
            }

            var user = http.User;
            var tenant = user.FindFirstValue("tid") ??
                user.FindFirstValue("http://schemas.microsoft.com/identity/claims/tenantid") ?? "local-development";
            var objectId = user.FindFirstValue("oid") ??
                user.FindFirstValue("http://schemas.microsoft.com/identity/claims/objectidentifier") ?? "local-development";

            return new AdminActorDto(tenant, objectId, http.TraceIdentifier);
        }
    }
}
