using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services;

public sealed class LocalDataPathService(Configuration.ClientEnvironmentOptions environment) : ILocalDataPathService
{
    public string DataRoot => environment.ExpandedDataRoot;

    public string TasksRoot => environment.TasksRoot;

    public string CloudMigrationBackupsRoot => environment.CloudMigrationBackupsRoot;

    public string CloudOffboardingBackupsRoot => environment.CloudOffboardingBackupsRoot;
}
