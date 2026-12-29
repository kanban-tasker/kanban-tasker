using KanbanTasker.Application.Ai.Region;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Ai.Region;

/// <summary>One short-lived request decision, shared by admission and provider dispatch.</summary>
public sealed class HttpAiRegionContext(
    IHttpContextAccessor accessor,
    MaxMindCountryDatabase database,
    IOptions<AiRegionOptions> options) : IAiRegionContext
{
    private AiRegionLocation? _location;

    public AiRegionLocation Resolve() => _location ??= ResolveCurrentRequest();

    private AiRegionLocation ResolveCurrentRequest()
    {
        if (!options.Value.IngressVerified)
        {
            return new(null, false);
        }

        var address = PublicClientAddress.Normalize(accessor.HttpContext?.Connection.RemoteIpAddress);
        return address is null ? new(null, true) : database.Lookup(address);
    }
}
