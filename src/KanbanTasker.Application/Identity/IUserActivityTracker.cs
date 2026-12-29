namespace KanbanTasker.Application.Identity;

public interface IUserActivityTracker
{
    Task RecordSeenAsync(int userProfileId, CancellationToken cancellationToken = default);
}
