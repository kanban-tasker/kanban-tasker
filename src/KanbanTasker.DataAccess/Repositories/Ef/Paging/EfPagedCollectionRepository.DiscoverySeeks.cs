using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    private static IOrderedQueryable<WorkspaceMemberEntity> OrderDiscoveryWorkspaces(
        IQueryable<WorkspaceMemberEntity> query,
        PagePosition? position,
        bool backward,
        bool inclusive,
        string collation)
    {
        if (position is { } after)
        {
            query = backward
                ? query.Where(member => string.Compare(EF.Functions.Collate(PagingTextFunctions.Fold(member.Workspace!.Name), collation), PagingTextFunctions.Fold(after.Text)) < 0 ||
                    (EF.Functions.Collate(PagingTextFunctions.Fold(member.Workspace.Name), collation) == PagingTextFunctions.Fold(after.Text) && member.WorkspaceId < after.Id))
                : query.Where(member => string.Compare(EF.Functions.Collate(PagingTextFunctions.Fold(member.Workspace!.Name), collation), PagingTextFunctions.Fold(after.Text)) > 0 ||
                    (EF.Functions.Collate(PagingTextFunctions.Fold(member.Workspace.Name), collation) == PagingTextFunctions.Fold(after.Text) &&
                        (member.WorkspaceId > after.Id || (inclusive && member.WorkspaceId == after.Id))));
        }

        return backward
            ? query.OrderByDescending(member => EF.Functions.Collate(PagingTextFunctions.Fold(member.Workspace!.Name), collation)).ThenByDescending(member => member.WorkspaceId)
            : query.OrderBy(member => EF.Functions.Collate(PagingTextFunctions.Fold(member.Workspace!.Name), collation)).ThenBy(member => member.WorkspaceId);
    }

    private static IOrderedQueryable<BoardEntity> OrderDiscoveryBoards(
        IQueryable<BoardEntity> query,
        PagePosition? position,
        bool backward,
        bool inclusive,
        string collation)
    {
        if (position is { } after)
        {
            query = backward
                ? query.Where(board => string.Compare(EF.Functions.Collate(PagingTextFunctions.Fold(board.Name), collation), PagingTextFunctions.Fold(after.Text)) < 0 ||
                    (EF.Functions.Collate(PagingTextFunctions.Fold(board.Name), collation) == PagingTextFunctions.Fold(after.Text) && board.Id < after.Id))
                : query.Where(board => string.Compare(EF.Functions.Collate(PagingTextFunctions.Fold(board.Name), collation), PagingTextFunctions.Fold(after.Text)) > 0 ||
                    (EF.Functions.Collate(PagingTextFunctions.Fold(board.Name), collation) == PagingTextFunctions.Fold(after.Text) &&
                        (board.Id > after.Id || (inclusive && board.Id == after.Id))));
        }

        return backward
            ? query.OrderByDescending(board => EF.Functions.Collate(PagingTextFunctions.Fold(board.Name), collation)).ThenByDescending(board => board.Id)
            : query.OrderBy(board => EF.Functions.Collate(PagingTextFunctions.Fold(board.Name), collation)).ThenBy(board => board.Id);
    }

    private static IOrderedQueryable<TaskListEntity> OrderDiscoveryLists(
        IQueryable<TaskListEntity> query,
        PagePosition? position,
        bool backward,
        bool inclusive)
    {
        if (position is { } after)
        {
            query = backward
                ? query.Where(list => list.SortOrder < after.Order || (list.SortOrder == after.Order && list.Id < after.Id))
                : query.Where(list => list.SortOrder > after.Order ||
                    (list.SortOrder == after.Order && (list.Id > after.Id || (inclusive && list.Id == after.Id))));
        }

        return backward ? query.OrderByDescending(list => list.SortOrder).ThenByDescending(list => list.Id)
            : query.OrderBy(list => list.SortOrder).ThenBy(list => list.Id);
    }

    private static (IReadOnlyList<T> Items, PagePosition? Next, long? Count, PageCountsDto? Counts, ListItemPageCountsDto? ItemCounts)
        ReverseDiscoverySlice<T>((IReadOnlyList<T> Items, PagePosition? Next, long? Count, PageCountsDto? Counts, ListItemPageCountsDto? ItemCounts) slice) =>
        (slice.Items.Reverse().ToArray(), slice.Next, slice.Count, slice.Counts, slice.ItemCounts);
}
