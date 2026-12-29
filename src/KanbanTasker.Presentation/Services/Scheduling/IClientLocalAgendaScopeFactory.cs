using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

/// <summary>Retains the local agenda's selected workspace set across a multi-read snapshot.</summary>
public interface IClientLocalAgendaScopeFactory
{
    IAgendaService CaptureLocalScope();
}
