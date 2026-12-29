using KanbanTasker.Shared.Services;

namespace KanbanTasker.Services.Maintenance;

public static class BestEffortMaintenanceRunner
{
    public static async Task RunAsync(
        Func<CancellationToken, Task> operation,
        ILoggerService logger,
        string failureMessage,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentException.ThrowIfNullOrWhiteSpace(failureMessage);

        try
        {
            await operation(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.Error($"{failureMessage} ErrorType={ex.GetType().Name}");
        }
    }
}
