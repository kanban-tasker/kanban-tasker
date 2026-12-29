using KanbanTasker.Application.Ai.Region;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Ai.Region;

/// <summary>One aggregate observation per request; no address, country or account identifiers.</summary>
public sealed class ObservedAiRegionalPolicy(IAiRegionContext context) : IAiRegionalPolicy
{
    private readonly AiRegionalPolicy _policy = new(context);
    private bool _observed;

    public AiAvailabilityDto GetAvailability()
    {
        var availability = _policy.GetAvailability();
        if (!_observed)
        {
            _observed = true;
            AiRegionMetrics.Decisions.Add(1,
                new("outcome", availability.Available ? "allowed" : availability.Reason),
                new("policy_version", availability.PolicyVersion));
        }

        return availability;
    }

    public void EnsureNewWorkAllowed()
    {
        var availability = GetAvailability();
        if (!availability.Available)
        {
            throw new AiRegionDeniedException(availability);
        }
    }
}
