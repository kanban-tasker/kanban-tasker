using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Ai.Region;

public sealed class AiRegionDeniedException(AiAvailabilityDto availability)
    : Exception(availability.Reason switch
    {
        AiAvailabilityDto.Unsupported => "Kora isn't available in your current region.",
        AiAvailabilityDto.Unverified => "Kora couldn't verify your current region.",
        _ => "Kora's regional availability check is temporarily unavailable."
    })
{
    public AiAvailabilityDto Availability { get; } = availability;
}
