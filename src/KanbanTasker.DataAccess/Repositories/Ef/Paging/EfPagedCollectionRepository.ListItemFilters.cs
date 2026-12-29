using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    private static IQueryable<TaskListItemEntity> FilterListItems(
        KanbanDbContext db,
        IQueryable<TaskListItemEntity> query,
        TaskListItemSearchOptions options)
    {
        query = query.Where(item => options.IncludeArchived || item.ArchivedAt == null);
        query = options.Completion switch
        {
            TaskListItemCompletion.Open => query.Where(item => !item.IsCompleted),
            TaskListItemCompletion.Completed => query.Where(item => item.IsCompleted),
            TaskListItemCompletion.All => query,
            _ => options.IncludeCompleted ? query : query.Where(item => !item.IsCompleted)
        };
        query = options.DuePresence switch
        {
            TaskListItemDuePresence.Dated => query.Where(item => item.DueAt != null),
            TaskListItemDuePresence.Undated => query.Where(item => item.DueAt == null),
            _ => query
        };

        if (!string.IsNullOrEmpty(options.Query))
        {
            var collation = PagingTextCollation(db);
            query = query.Where(item =>
                EF.Functions.Collate(PagingTextFunctions.Fold(item.Title), collation).Contains(PagingTextFunctions.Fold(options.Query)) ||
                (options.SearchScope != TaskListItemSearchScope.TitleAndTags &&
                    EF.Functions.Collate(PagingTextFunctions.Fold(item.Notes), collation).Contains(PagingTextFunctions.Fold(options.Query))) ||
                (options.SearchScope != TaskListItemSearchScope.TitleAndNotes &&
                    EF.Functions.Collate(PagingTextFunctions.Fold(item.Tags), collation).Contains(PagingTextFunctions.Fold(options.Query))));
        }

        return FilterListDates(db, query, options);
    }
}
