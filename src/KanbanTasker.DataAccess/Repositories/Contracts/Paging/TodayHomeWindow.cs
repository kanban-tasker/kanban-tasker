namespace KanbanTasker.DataAccess.Repositories.Contracts;

/// <summary>Application-normalized Home boundaries; clients cannot provide these persistence bounds.</summary>
public sealed record TodayHomeWindow(DateTimeOffset AsOf, DateTimeOffset DayStart,
    DateTimeOffset DayEnd, DateTimeOffset UpcomingEnd);
