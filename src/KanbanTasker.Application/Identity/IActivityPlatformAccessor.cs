namespace KanbanTasker.Application.Identity;

/// <summary>Coarse, optional reporting hint for an already authenticated actor. Never used for access decisions.</summary>
public interface IActivityPlatformAccessor
{
    string? ForProfile(int userProfileId);
}
