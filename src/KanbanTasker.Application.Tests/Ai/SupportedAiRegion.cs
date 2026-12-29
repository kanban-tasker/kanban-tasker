using KanbanTasker.Application.Ai.Region;

namespace KanbanTasker.Application.Tests;

internal sealed class SupportedAiRegion : IAiRegionContext
{
    public AiRegionLocation Resolve() => new("US", true);
}
