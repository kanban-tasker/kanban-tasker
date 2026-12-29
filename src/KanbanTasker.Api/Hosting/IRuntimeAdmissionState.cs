namespace KanbanTasker.Api.Hosting;

public interface IRuntimeAdmissionState
{
    bool IsAvailable { get; }
}
