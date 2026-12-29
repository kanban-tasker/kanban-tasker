using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

public static class RuntimeProtocolCompatibility
{
    public static async Task RequireAsync(KanbanDbContext db, int? apiProtocol, int? workerProtocol,
        CancellationToken cancellationToken = default)
    {
        var row = await db.Set<RuntimeCompatibilityEntity>().AsNoTracking()
            .SingleOrDefaultAsync(value => value.Name == "kanban", cancellationToken);
        if (row is null || !ValidRange(row.MinimumApiProtocol, row.MaximumApiProtocol)
            || !ValidRange(row.MinimumWorkerProtocol, row.MaximumWorkerProtocol)
            || !Supported(apiProtocol, row.MinimumApiProtocol, row.MaximumApiProtocol)
            || !Supported(workerProtocol, row.MinimumWorkerProtocol, row.MaximumWorkerProtocol))
            throw new InvalidOperationException("This binary's API/worker protocol is incompatible with the deployed database envelope.");
    }

    private static bool ValidRange(int minimum, int maximum) => minimum > 0 && maximum >= minimum;

    private static bool Supported(int? value, int minimum, int maximum) =>
        value is null || value >= minimum && value <= maximum;
}
