using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Ai.Region;

public interface IAiRegionalPolicy
{
    AiAvailabilityDto GetAvailability();

    void EnsureNewWorkAllowed();
}
