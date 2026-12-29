using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess;

internal static class SqliteLegacyTableNameNormalizer
{
    private const string LegacyTablePrefix = "tbl";
    private const string LegacyIndexPrefix = "IX_tbl";
    private const string CurrentIndexPrefix = "IX_";

    public static void Normalize(KanbanDbContext db)
    {
        if (!db.Database.IsSqlite())
        {
            return;
        }

        var connection = db.Database.GetDbConnection();
        var closeConnection = connection.State == ConnectionState.Closed;

        if (closeConnection)
        {
            connection.Open();
        }

        try
        {
            using var transaction = connection.BeginTransaction();
            NormalizeTables(db, connection, transaction);
            NormalizeIndexes(connection, transaction);
            transaction.Commit();
        }
        finally
        {
            if (closeConnection)
            {
                connection.Close();
            }
        }
    }

    private static void NormalizeTables(
        KanbanDbContext db,
        DbConnection connection,
        DbTransaction transaction)
    {
        var existingTables = ReadObjectNames(connection, transaction, "table");
        if (!existingTables.Contains("__EFMigrationsHistory"))
        {
            return;
        }

        var currentTables = db.Model.GetEntityTypes()
            .Select(entityType => entityType.GetTableName())
            .Where(tableName => !string.IsNullOrWhiteSpace(tableName))
            .Select(tableName => tableName!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(tableName => tableName, StringComparer.Ordinal);

        foreach (var currentTable in currentTables)
        {
            var legacyTable = $"{LegacyTablePrefix}{currentTable}";
            if (!existingTables.Contains(legacyTable) || existingTables.Contains(currentTable))
            {
                continue;
            }

            ExecuteNonQuery(
                connection,
                transaction,
                $"ALTER TABLE {QuoteIdentifier(legacyTable)} RENAME TO {QuoteIdentifier(currentTable)};");

            existingTables.Remove(legacyTable);
            existingTables.Add(currentTable);
        }
    }

    private static void NormalizeIndexes(DbConnection connection, DbTransaction transaction)
    {
        var indexes = ReadLegacyIndexes(connection, transaction);
        var existingIndexes = ReadObjectNames(connection, transaction, "index");

        foreach (var index in indexes)
        {
            var currentName = $"{CurrentIndexPrefix}{index.Name[LegacyIndexPrefix.Length..]}";
            if (existingIndexes.Contains(currentName))
            {
                ExecuteNonQuery(
                    connection,
                    transaction,
                    $"DROP INDEX {QuoteIdentifier(index.Name)};");
                continue;
            }

            var currentSql = ReplaceIndexName(index.Sql, index.Name, currentName);
            ExecuteNonQuery(
                connection,
                transaction,
                $"DROP INDEX {QuoteIdentifier(index.Name)};");
            ExecuteNonQuery(connection, transaction, currentSql);
            existingIndexes.Add(currentName);
        }
    }

    private static HashSet<string> ReadObjectNames(
        DbConnection connection,
        DbTransaction transaction,
        string objectType)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = $type;";

        var typeParameter = command.CreateParameter();
        typeParameter.ParameterName = "$type";
        typeParameter.Value = objectType;
        command.Parameters.Add(typeParameter);

        var names = new HashSet<string>(StringComparer.Ordinal);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private static IReadOnlyList<LegacyIndex> ReadLegacyIndexes(
        DbConnection connection,
        DbTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT name, sql FROM sqlite_master " +
            "WHERE type = 'index' AND name LIKE 'IX_tbl%' AND sql IS NOT NULL " +
            "ORDER BY name;";

        var indexes = new List<LegacyIndex>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            indexes.Add(new LegacyIndex(reader.GetString(0), reader.GetString(1)));
        }

        return indexes;
    }

    private static string ReplaceIndexName(string sql, string legacyName, string currentName)
    {
        var quotedLegacyName = QuoteIdentifier(legacyName);
        if (sql.Contains(quotedLegacyName, StringComparison.Ordinal))
        {
            return sql.Replace(
                quotedLegacyName,
                QuoteIdentifier(currentName),
                StringComparison.Ordinal);
        }

        var nameOffset = sql.IndexOf(legacyName, StringComparison.Ordinal);
        if (nameOffset < 0)
        {
            throw new InvalidOperationException($"Could not normalize SQLite index '{legacyName}'.");
        }

        return string.Concat(
            sql.AsSpan(0, nameOffset),
            currentName,
            sql.AsSpan(nameOffset + legacyName.Length));
    }

    private static void ExecuteNonQuery(
        DbConnection connection,
        DbTransaction transaction,
        string commandText)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = commandText;
        command.ExecuteNonQuery();
    }

    private static string QuoteIdentifier(string identifier) =>
        $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    private sealed record LegacyIndex(string Name, string Sql);
}
