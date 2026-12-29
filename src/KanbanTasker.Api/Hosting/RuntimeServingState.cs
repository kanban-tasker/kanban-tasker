namespace KanbanTasker.Api.Hosting;

/// <summary>Startup and draining state are process-local and never grant distributed ownership.</summary>
public sealed class RuntimeServingState(IHostApplicationLifetime lifetime)
{
    private int initialized;

    public bool IsInitialized => Volatile.Read(ref initialized) == 1;

    public bool IsDraining => lifetime.ApplicationStopping.IsCancellationRequested;

    public void MarkInitialized() => Volatile.Write(ref initialized, 1);
}
