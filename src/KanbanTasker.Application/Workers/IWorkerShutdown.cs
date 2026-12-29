namespace KanbanTasker.Application.Workers;

/// <summary>Separates stopping discovery/claims from the bounded drain of already-owned work.</summary>
public interface IWorkerShutdown
{
    CancellationToken StoppingToken { get; }

    CancellationToken ProcessingToken { get; }
}
