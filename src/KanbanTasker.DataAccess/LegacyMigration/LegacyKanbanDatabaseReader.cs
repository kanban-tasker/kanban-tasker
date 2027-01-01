using Microsoft.Data.Sqlite;

namespace KanbanTasker.DataAccess.LegacyMigration;

internal sealed class LegacyKanbanDatabaseReader
{
    private static readonly string[] RequiredBoardColumns = ["Id", "Name", "Notes"];
    private static readonly string[] RequiredColumnColumns = ["Id", "BoardID", "ColumnName", "Position", "MaxTaskLimit"];
    private static readonly string[] RequiredTaskColumns =
    [
        "Id", "BoardID", "DateCreated", "Title", "Description", "Category", "ColumnIndex",
        "ColorKey", "Tags"
    ];

    public bool CanRead(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return false;
            }

            using var connection = CreateReadOnlyConnection(path);
            connection.Open();
            return HasRequiredSchema(connection);
        }
        catch
        {
            return false;
        }
    }

    public LegacyKanbanDatabase Read(string path)
    {
        using var connection = CreateReadOnlyConnection(path);
        connection.Open();
        if (!HasRequiredSchema(connection))
        {
            throw new InvalidOperationException("The selected database is not a supported legacy Kanban Tasker database.");
        }

        var database = new LegacyKanbanDatabase();
        ReadBoards(connection, database);
        ReadColumns(connection, database);
        ReadTasks(connection, database);
        return database;
    }

    internal static SqliteConnection CreateReadOnlyConnection(string path)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        };
        return new SqliteConnection(builder.ToString());
    }

    private static bool HasRequiredSchema(SqliteConnection connection) =>
        HasColumns(connection, "tblBoards", RequiredBoardColumns) &&
        HasColumns(connection, "tblColumns", RequiredColumnColumns) &&
        HasColumns(connection, "tblTasks", RequiredTaskColumns);

    private static bool HasColumns(SqliteConnection connection, string tableName, IReadOnlyCollection<string> columns)
    {
        var actual = GetColumns(connection, tableName);
        return columns.All(actual.Contains);
    }

    private static HashSet<string> GetColumns(SqliteConnection connection, string tableName)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM pragma_table_info(@table)";
        command.Parameters.AddWithValue("@table", tableName);
        using var reader = command.ExecuteReader();
        var actual = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            actual.Add(GetString(reader, "name"));
        }

        return actual;
    }

    private static void ReadBoards(SqliteConnection connection, LegacyKanbanDatabase database)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Name, Notes FROM tblBoards ORDER BY Id";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            database.Boards.Add(new LegacyBoard
            {
                Id = GetInt32(reader, "Id"),
                Name = GetString(reader, "Name"),
                Notes = GetString(reader, "Notes")
            });
        }
    }

    private static void ReadColumns(SqliteConnection connection, LegacyKanbanDatabase database)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, BoardID, ColumnName, Position, MaxTaskLimit FROM tblColumns ORDER BY BoardID, Position, Id";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            database.Columns.Add(new LegacyColumn
            {
                Id = GetInt32(reader, "Id"),
                BoardId = GetInt32(reader, "BoardID"),
                ColumnName = GetString(reader, "ColumnName"),
                Position = GetInt32(reader, "Position"),
                MaxTaskLimit = GetInt32(reader, "MaxTaskLimit")
            });
        }
    }

    private static void ReadTasks(SqliteConnection connection, LegacyKanbanDatabase database)
    {
        using var command = connection.CreateCommand();
        var columns = GetColumns(connection, "tblTasks");
        command.CommandText = $"""
            SELECT Id, BoardID, DateCreated, Title, Description, Category, ColumnIndex, ColorKey, Tags,
                   {SelectOptionalColumn(columns, "DueDate")},
                   {SelectOptionalColumn(columns, "FinishDate")},
                   {SelectOptionalColumn(columns, "TimeDue")},
                   {SelectOptionalColumn(columns, "ReminderTime")},
                   {SelectOptionalColumn(columns, "StartDate")}
            FROM tblTasks
            ORDER BY BoardID, Category, ColumnIndex, Id
            """;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            database.Tasks.Add(new LegacyTask
            {
                Id = GetInt32(reader, "Id"),
                BoardId = GetInt32(reader, "BoardID"),
                DateCreated = GetString(reader, "DateCreated"),
                Title = GetString(reader, "Title"),
                Description = GetString(reader, "Description"),
                Category = GetString(reader, "Category"),
                ColumnIndex = GetInt32(reader, "ColumnIndex"),
                ColorKey = GetString(reader, "ColorKey"),
                Tags = GetString(reader, "Tags"),
                DueDate = GetString(reader, "DueDate"),
                FinishDate = GetString(reader, "FinishDate"),
                TimeDue = GetString(reader, "TimeDue"),
                ReminderTime = GetString(reader, "ReminderTime"),
                StartDate = GetString(reader, "StartDate")
            });
        }
    }

    private static int GetInt32(SqliteDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? 0 : Convert.ToInt32(reader.GetValue(ordinal));
    }

    private static string GetString(SqliteDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? string.Empty : Convert.ToString(reader.GetValue(ordinal)) ?? string.Empty;
    }

    private static string SelectOptionalColumn(HashSet<string> columns, string columnName) =>
        columns.Contains(columnName) ? columnName : $"NULL AS {columnName}";
}
