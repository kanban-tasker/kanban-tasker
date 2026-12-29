using KanbanTasker.DataAccess.Queries;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    // Casing belongs to the database deployment; clients must not resort returned
    // pages. Binary comparison keeps normalized ties and cursor comparisons aligned.
    private static string PagingTextCollation(KanbanDbContext db) => PagingTextFunctions.Collation(db);
}
