using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Services;

/// <summary>Bounded status observation only; never admits or replays deletion.</summary>
public sealed class ClientAccountDeletionObserver(TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    public async Task<AccountDeletionOperationDto> ObserveAsync(AccountDeletionOperationDto initial,
        Func<Task<AccountDeletionOperationDto?>> read, Func<AccountDeletionOperationDto, Task> publish,
        Func<bool> ownsContext, CancellationToken cancellationToken = default)
    {
        var operation = initial;
        var waited = TimeSpan.Zero;
        for (var attempt = 0; attempt < 12 && operation.State == "pending" && ownsContext(); attempt++)
        {
            var delay = TimeSpan.FromSeconds(Math.Max(1, operation.RetryAfterSeconds));
            if (waited + delay > TimeSpan.FromMinutes(1)) return operation;
            waited += delay;
            await Task.Delay(delay, _clock, cancellationToken);
            if (!ownsContext()) return operation;
            var next = await read();
            if (next is null || !ownsContext()) return operation;
            operation = next;
            await publish(operation);
        }
        return operation;
    }
}
