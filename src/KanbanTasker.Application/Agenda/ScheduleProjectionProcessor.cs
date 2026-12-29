using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Application.Workers;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Application.Agenda;

public sealed class ScheduleProjectionProcessor(IScheduleProjectionRepository repository, IOptions<ScheduleProjectionOptions> options,
    IWorkerShutdown? shutdown = null)
{
    public async Task ProcessAsync(Guid projectionId, CancellationToken cancellationToken)
    {
        using var claims = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown?.StoppingToken ?? default);
        var work = await repository.TryClaimAsync(projectionId, 120, claims.Token);
        if (work is null) return;
        if (work.AttemptCount > options.Value.MaximumAttempts)
        {
            await repository.FailAsync(work, "paging_projection_attempts_exhausted", cancellationToken);
            return;
        }

        using var ownership = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var renewal = RenewAsync(work, ownership);
        try
        {
            await BuildAsync(work, ownership.Token);
        }
        catch (CollectionPageException exception) when (exception.Code != "paging_projection_ownership_lost")
        {
            await repository.FailAsync(work, exception.Code, ownership.Token);
        }
        catch (ArgumentOutOfRangeException)
        {
            await repository.FailAsync(work, "paging_projection_invalid_schedule", ownership.Token);
        }
        finally
        {
            await ownership.CancelAsync();
            await renewal;
        }
    }

    private async Task BuildAsync(ScheduleProjectionWork work, CancellationToken cancellationToken)
    {
        while (true)
        {
            var batch = await repository.ReadSourceBatchAsync(work, options.Value.SourceBatchSize, cancellationToken);
            if (batch.Tasks.Count != 0)
            {
                // Named-zone conversion belongs to the occurrence builder. Keep the
                // historical fixed-offset path only for clients that omit the zone.
                var tasks = work.Query.TimeZoneId is null
                    ? batch.Tasks.Select(task => ScheduleTaskDisplayMapper.ToDisplayOffset(task, work.Query.From!.Value.Offset)).ToArray()
                    : batch.Tasks;
                ValidateExpansionBudget(tasks, work.Query);
                var occurrences = ScheduleOccurrenceBuilder.Build(tasks, work.Query).Occurrences
                    .Select(occurrence => new ScheduleProjectedOccurrence(occurrence, TaskPriorityPolicy.Rank(occurrence.Priority))).ToArray();
                cancellationToken.ThrowIfCancellationRequested();
                var lastTaskId = batch.Tasks[^1].Id;
                if (!await repository.AppendAsync(work, lastTaskId, batch.Tasks.Count, occurrences, options.Value.Limits(), cancellationToken))
                    return;
                work = work with { LastTaskId = lastTaskId };
            }

            if (!batch.HasMore)
            {
                await repository.CompleteAsync(work, options.Value.RetentionMinutes, cancellationToken);
                return;
            }
        }
    }

    private static void ValidateExpansionBudget(IReadOnlyList<KanbanTasker.Shared.Dto.AgendaTaskDto> tasks, KanbanTasker.Shared.Dto.AgendaQuery query)
    {
        // The legacy builder has a 2048-iteration safety guard. A page projection must
        // never mistake that guard for a complete occurrence set. Reject a conservatively
        // oversized expansion explicitly, before invoking it; legacy routes are unchanged.
        foreach (var task in tasks)
        {
            var minimumDays = task.RecurrenceKind switch
            {
                "Daily" => 1L,
                "Weekly" => 7L,
                "Monthly" => 28L,
                _ => 0L
            };
            if (minimumDays == 0) continue;
            if (task.RecurrenceKind == "Weekly" && task.RecurrenceInterval > int.MaxValue / 7)
                throw new CollectionPageException("paging_projection_invalid_schedule", "The recurrence interval is invalid.");
            minimumDays *= Math.Max(1, task.RecurrenceInterval);
            var duration = task.StartAt.HasValue && task.EndAt > task.StartAt ? (task.EndAt.Value - task.StartAt.Value).TotalDays : 0;
            var maximumOccurrences = ((query.To!.Value - query.From!.Value).TotalDays + duration) / minimumDays + 2;
            if (maximumOccurrences > 2048)
                throw new CollectionPageException("paging_projection_limit", "A recurring work block exceeds the supported expansion budget. Narrow or revise the schedule.");
            var earliestAnchor = new[] { task.DueAt, task.StartAt }.Where(value => value.HasValue).Min();
            if (earliestAnchor.HasValue && (query.From!.Value - earliestAnchor.Value).TotalDays / minimumDays > 100_000)
                throw new CollectionPageException("paging_projection_limit", "The recurrence anchor exceeds the supported preparation budget. Revise the schedule anchor.");
        }
    }

    private async Task RenewAsync(ScheduleProjectionWork work, CancellationTokenSource ownership)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            while (await timer.WaitForNextTickAsync(ownership.Token))
            {
                if (!await repository.RenewAsync(work.State.Id, work.AttemptToken, 120, ownership.Token))
                {
                    await ownership.CancelAsync();
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (ownership.IsCancellationRequested)
        {
        }
        catch
        {
            await ownership.CancelAsync();
        }
    }
}
