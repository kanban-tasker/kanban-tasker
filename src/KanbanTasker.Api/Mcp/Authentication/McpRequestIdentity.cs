using System.Globalization;
using KanbanTasker.Api.Identity;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.Application.Identity;

namespace KanbanTasker.Api.Mcp.Authentication;

/// <summary>Assigned only to the SDK endpoint by the host, never inferred from a header.</summary>
public sealed class McpEndpointMetadata;

internal sealed record McpRequestIdentity(DelegatedExecutionContext Context);

public sealed class McpExecutionContextAccessor(IHttpContextAccessor httpContextAccessor)
    : IDelegatedExecutionContextAccessor
{
    public DelegatedExecutionContext GetRequiredContext()
    {
        var http = httpContextAccessor.HttpContext;
        if (http?.GetEndpoint()?.Metadata.GetMetadata<McpEndpointMetadata>() is null)
        {
            throw new DelegatedAccessDeniedException();
        }

        return http.Features.Get<McpRequestIdentity>()?.Context
            ?? throw new DelegatedAccessDeniedException();
    }
}

public sealed class McpCurrentUserAccessor(
    IHttpContextAccessor httpContextAccessor,
    HttpCurrentUserAccessor ordinaryUser,
    IDelegatedExecutionContextAccessor delegatedUser) : ICurrentUserAccessor
{
    public CurrentUser GetCurrentUser()
    {
        if (httpContextAccessor.HttpContext?.GetEndpoint()?.Metadata.GetMetadata<McpEndpointMetadata>() is null)
        {
            return ordinaryUser.GetCurrentUser();
        }

        var context = delegatedUser.GetRequiredContext();

        return new CurrentUser(
            "KanbanDelegated",
            context.UserProfileId.ToString(CultureInfo.InvariantCulture),
            string.Empty,
            string.Empty,
            context.UserProfileId);
    }
}
