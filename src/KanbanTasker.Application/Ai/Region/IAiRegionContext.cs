namespace KanbanTasker.Application.Ai.Region;

/// <summary>Infrastructure resolves only the current request, never an account's stored location.</summary>
public interface IAiRegionContext
{
    AiRegionLocation Resolve();
}

public sealed record AiRegionLocation(string? CountryCode, bool ResolverAvailable);
