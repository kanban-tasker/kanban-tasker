namespace KanbanTasker.Api.RateLimiting;

public interface ISharedRateLimitReadiness
{
    bool IsReady { get; }
}
