using KanbanTasker.DataAccess.Configuration;

namespace KanbanTasker.Api.Hosting;

public enum RuntimeTopology
{
    Single,
    Multi
}

public enum RuntimeRole
{
    Combined,
    Api,
    Worker
}

public enum RuntimeMigrations
{
    Auto,
    Explicit
}

public enum SharedStateProvider
{
    Memory,
    Redis,
    Postgres
}

public sealed class RuntimeOptions
{
    public const string SectionName = "Runtime";

    public RuntimeTopology Topology { get; init; } = RuntimeTopology.Single;

    public RuntimeRole Role { get; init; } = RuntimeRole.Combined;

    public RuntimeMigrations Migrations { get; init; } = RuntimeMigrations.Auto;
}

public sealed class SharedStateOptions
{
    public const string SectionName = "SharedState";

    public SharedStateProvider Provider { get; init; } = SharedStateProvider.Memory;
}

public sealed record RuntimeProfile(
    RuntimeOptions Runtime,
    SharedStateOptions SharedState,
    KanbanDatabaseProvider DatabaseProvider)
{
    public bool StartsWorkers => Runtime.Role is RuntimeRole.Worker or RuntimeRole.Combined;

    public bool ServesProductApi => Runtime.Role is RuntimeRole.Api or RuntimeRole.Combined;
}
