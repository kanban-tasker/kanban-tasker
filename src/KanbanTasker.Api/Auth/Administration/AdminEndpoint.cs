using Microsoft.AspNetCore.Authorization;

namespace KanbanTasker.Api.Auth;

public static class AdminEndpoint
{
    public static bool IsAdministrative(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetOrderedMetadata<IAuthorizeData>()
            .Any(data => data.Policy == "AdminAccess") == true;
}
