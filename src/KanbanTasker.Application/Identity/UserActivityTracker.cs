using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Queries;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Application.Identity;

public sealed class UserActivityTracker(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IOptions<UserActivityOptions> options,
    TimeProvider timeProvider,
    ILogger<UserActivityTracker> logger,
    IActivityPlatformAccessor? platform = null) : IUserActivityTracker, IDisposable
{
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(10);
    private readonly UserActivityAttemptCache _attempts = new();

    public async Task RecordSeenAsync(int userProfileId, CancellationToken cancellationToken = default)
    {
        if (userProfileId <= 0)
        {
            return;
        }

        var now = timeProvider.GetUtcNow();
        var interval = NormalizeInterval(options.Value.LastSeenUpdateInterval);
        if (!_attempts.TryBegin(userProfileId, now, interval))
        {
            return;
        }

        try
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            await UserActivityWrites.AdvanceAsync(db, userProfileId, now, cancellationToken, platform?.ForProfile(userProfileId));
        }
        catch (OperationCanceledException)
        {
            _attempts.ForgetFailedAttempt(userProfileId, now);
            throw;
        }
        catch (Exception ex)
        {
            _attempts.ForgetFailedAttempt(userProfileId, now);
            logger.LogDebug(
                "Failed to update the user activity timestamp. ErrorType={ErrorType}",
                ex.GetType().FullName);
        }
    }

    public void Dispose() => _attempts.Dispose();

    private static TimeSpan NormalizeInterval(TimeSpan interval) =>
        interval <= TimeSpan.Zero ? DefaultInterval : interval;
}
