using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

public sealed class AgendaDisplayPreferences(ISettingsService settings)
{
    public static string Key(AgendaDisplayPage page) => $"AgendaDisplay.{page}";
    public AgendaDisplayMode Read(AgendaDisplayPage page) =>
        settings.Get(Key(page), nameof(AgendaDisplayMode.Compact)) == nameof(AgendaDisplayMode.Detailed)
            ? AgendaDisplayMode.Detailed : AgendaDisplayMode.Compact;
    public void Write(AgendaDisplayPage page, AgendaDisplayMode value) =>
        settings.Set(Key(page), value == AgendaDisplayMode.Detailed ? nameof(AgendaDisplayMode.Detailed) : nameof(AgendaDisplayMode.Compact));
}
