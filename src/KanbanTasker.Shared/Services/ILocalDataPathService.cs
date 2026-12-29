namespace KanbanTasker.Shared.Services;

public interface ILocalDataPathService
{
    string DataRoot { get; }

    string TasksRoot { get; }

    string CloudMigrationBackupsRoot { get; }

    string CloudOffboardingBackupsRoot { get; }
}
