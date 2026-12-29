namespace KanbanTasker.DataAccess.Configuration;

public sealed class KanbanDataAccessOptions
{
    public KanbanDatabaseProvider Provider { get; set; } = KanbanDatabaseProvider.Sqlite;
    public string ConnectionString { get; set; } = string.Empty;
    public string MigrationsAssembly { get; set; } = string.Empty;
    public DatabaseResourceBudget Budget { get; set; } = new();
}
