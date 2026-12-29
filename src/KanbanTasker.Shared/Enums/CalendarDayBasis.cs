namespace KanbanTasker.Shared.Enums;

public enum CalendarDayBasis
{
    /// <summary>Untimed UTC-midnight due dates retain their civil date.</summary>
    CivilDueDate,
    /// <summary>Every due date is an instant projected into the requested time zone.</summary>
    DueInstant
}
