using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public sealed record ScheduleProjectionLimits(
    int MaximumPending,
    int MaximumAccountProjections,
    long MaximumRetainedOccurrences,
    long MaximumAccountOccurrences,
    long MaximumProjectionOccurrences,
    int RetentionMinutes,
    int MaximumBuildMinutes,
    long MaximumRetainedFacets = 2_000_000,
    long MaximumAccountFacets = 100_000,
    long MaximumProjectionFacets = 100_000);

public sealed record ScheduleProjectionState(
    Guid Id,
    int AccountId,
    string SourceVersion,
    string Status,
    int ProcessedTaskCount,
    long ItemCount,
    string ErrorCode,
    DateTime ExpiresAt);

public sealed record ScheduleProjectionWork(
    ScheduleProjectionState State,
    string AttemptToken,
    int AttemptCount,
    int LastTaskId,
    AgendaQuery Query);

public sealed record ScheduleProjectionSourceBatch(IReadOnlyList<AgendaTaskDto> Tasks, bool HasMore);

public sealed record ScheduleProjectedOccurrence(ScheduleOccurrenceDto Occurrence, int PriorityRank);

public partial interface IScheduleProjectionRepository
{
    Task<ScheduleProjectionState> GetOrCreateAsync(int accountId, AgendaQuery query, ScheduleProjectionLimits limits, CancellationToken cancellationToken);

    Task<ScheduleProjectionState?> GetStatusAsync(int accountId, Guid projectionId, CancellationToken cancellationToken);

    Task RequireQueryAsync(int accountId, Guid projectionId, AgendaQuery query, CancellationToken cancellationToken);

    Task<CollectionPageResult<ScheduleOccurrenceDto>> ReadPageAsync(int accountId, Guid projectionId, int pageSize, PagePosition? after, CancellationToken cancellationToken,
        ScheduleOccurrenceSeekQuery? occurrenceSeek = null);

    Task<IReadOnlyList<Guid>> FindDueAsync(int limit, CancellationToken cancellationToken);

    Task<ScheduleProjectionWork?> TryClaimAsync(Guid projectionId, int leaseSeconds, CancellationToken cancellationToken);

    Task<bool> RenewAsync(Guid projectionId, string attemptToken, int leaseSeconds, CancellationToken cancellationToken);

    Task<ScheduleProjectionSourceBatch> ReadSourceBatchAsync(ScheduleProjectionWork work, int batchSize, CancellationToken cancellationToken);

    Task<bool> AppendAsync(ScheduleProjectionWork work, int lastTaskId, int processedTaskCount, IReadOnlyList<ScheduleProjectedOccurrence> occurrences, ScheduleProjectionLimits limits, CancellationToken cancellationToken);

    Task<bool> CompleteAsync(ScheduleProjectionWork work, int retentionMinutes, CancellationToken cancellationToken);

    Task<bool> FailAsync(ScheduleProjectionWork work, string errorCode, CancellationToken cancellationToken);

    Task<int> CleanupExpiredAsync(int limit, CancellationToken cancellationToken);
}
