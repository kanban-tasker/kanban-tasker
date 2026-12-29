using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Application.Agenda;

public sealed class ScheduleProjectionOptions
{
    public const string SectionName = "Paging:ScheduleProjection";

    public int MaximumWindowDays { get; set; } = 366;
    public int MaximumPending { get; set; } = 500;
    public int MaximumAccountProjections { get; set; } = 3;
    public long MaximumRetainedOccurrences { get; set; } = 2_000_000;
    public long MaximumAccountOccurrences { get; set; } = 100_000;
    public long MaximumProjectionOccurrences { get; set; } = 100_000;
    public long MaximumRetainedFacets { get; set; } = 2_000_000;
    public long MaximumAccountFacets { get; set; } = 100_000;
    public long MaximumProjectionFacets { get; set; } = 100_000;
    public int RetentionMinutes { get; set; } = 15;
    public int MaximumBuildMinutes { get; set; } = 15;
    public int WorkerConcurrency { get; set; } = 2;
    public int SourceBatchSize { get; set; } = 100;
    public int MaximumAttempts { get; set; } = 5;
    public int PollSeconds { get; set; } = 2;

    public bool IsValid() =>
        MaximumWindowDays is >= 1 and <= 366 && MaximumPending is >= 1 and <= 10_000 &&
        MaximumAccountProjections is >= 1 and <= 10 && MaximumRetainedOccurrences is >= 1 and <= 100_000_000 &&
        MaximumAccountOccurrences is >= 1 and <= 1_000_000 && MaximumProjectionOccurrences is >= 1 and <= 1_000_000 &&
        MaximumProjectionOccurrences <= MaximumAccountOccurrences && MaximumAccountOccurrences <= MaximumRetainedOccurrences &&
        MaximumRetainedFacets is >= 1 and <= 100_000_000 && MaximumAccountFacets is >= 1 and <= 1_000_000 &&
        MaximumProjectionFacets is >= 1 and <= 1_000_000 && MaximumProjectionFacets <= MaximumAccountFacets &&
        MaximumAccountFacets <= MaximumRetainedFacets &&
        RetentionMinutes is >= 1 and <= 60 && MaximumBuildMinutes is >= 1 and <= 30 &&
        WorkerConcurrency is >= 1 and <= 16 && SourceBatchSize is >= 1 and <= 100 &&
        MaximumAttempts is >= 1 and <= 10 && PollSeconds is >= 1 and <= 30;

    public ScheduleProjectionLimits Limits() => new(
        MaximumPending, MaximumAccountProjections, MaximumRetainedOccurrences,
        MaximumAccountOccurrences, MaximumProjectionOccurrences, RetentionMinutes, MaximumBuildMinutes,
        MaximumRetainedFacets, MaximumAccountFacets, MaximumProjectionFacets);
}
