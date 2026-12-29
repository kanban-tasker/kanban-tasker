using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

/// <summary>Server-side paging normalization, independent of the client device locale.</summary>
public static class PagingTextFunctions
{
    public static string Collation(KanbanDbContext db) => db.Database.IsSqlServer()
        ? "Latin1_General_100_BIN2"
        : db.Database.IsNpgsql() ? "C" : "BINARY";

    public static string Fold(string value) =>
        throw new InvalidOperationException("Paging text normalization must execute in the database.");
}
