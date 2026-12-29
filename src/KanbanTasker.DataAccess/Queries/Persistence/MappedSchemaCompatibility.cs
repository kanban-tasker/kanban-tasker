using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace KanbanTasker.DataAccess.Queries;

/// <summary>Validates this binary's mapped tables and columns without reading application rows.</summary>
public static class MappedSchemaCompatibility
{
    public static async Task RequireAsync(KanbanDbContext db, CancellationToken cancellationToken = default)
    {
        var sql = db.GetService<ISqlGenerationHelper>();
        var statements = db.Model.GetRelationalModel().Tables.Select(table =>
            $"SELECT {string.Join(", ", table.Columns.Select(column => sql.DelimitIdentifier(column.Name)))} "
            + $"FROM {sql.DelimitIdentifier(table.Name, table.Schema)} WHERE 1 = 0;");
        var connection = db.Database.GetDbConnection();
        var wasOpen = connection.State == ConnectionState.Open;
        try
        {
            if (!wasOpen) await db.Database.OpenConnectionAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = string.Join(Environment.NewLine, statements);
            command.CommandTimeout = 10;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.NextResultAsync(cancellationToken))
            {
                // Each result validates column binding, even when every table is empty.
            }
        }
        finally
        {
            if (!wasOpen) await db.Database.CloseConnectionAsync();
        }
    }
}
