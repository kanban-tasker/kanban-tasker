using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Api.Client;

public sealed class RemoteBoardServices(
    KanbanApiClient apiClient,
    IWorkspaceContext workspaceContext) : IBoardServices
{
    public RowOpResult<BoardDto> SaveBoard(BoardDto board) => RemoteCloudExceptionMapper.ExecuteMutation<BoardDto>(
        () => apiClient.SaveBoardAsync(WorkspaceId, board).GetAwaiter().GetResult());

    public RowOpResult DeleteBoard(int boardId)
    {
        apiClient.DeleteBoardAsync(WorkspaceId, boardId).WaitCloud();
        return new RowOpResult { Success = true };
    }

    public RowOpResult DeleteBoards(IReadOnlyList<int> boardIds)
    {
        foreach (var boardId in boardIds)
        {
            DeleteBoard(boardId);
        }

        return new RowOpResult { Success = true };
    }

    public List<BoardDto> GetBoards()
    {
        return apiClient.GetBoardsAsync(WorkspaceId).GetCloudResult().ToList();
    }
    public RowOpResult<BoardDto> ValidateBoard(RowOpResult<BoardDto> result) => result;
    public RowOpResult CreateColumns(int boardId) => new() { Success = true };
    public RowOpResult<ColumnDto> SaveColumn(ColumnDto column) =>
        Success(apiClient.SaveColumnAsync(WorkspaceId, column).GetCloudResult());
    public List<ColumnDto> GetColumns(int boardId) =>
        apiClient.GetColumnsAsync(WorkspaceId, boardId).GetCloudResult().ToList();
    public ColumnDto CreateColumn(ColumnDto column) =>
        apiClient.SaveColumnAsync(WorkspaceId, column).GetCloudResult();

    public RowOpResult DeleteColumn(ColumnDto column)
    {
        apiClient.DeleteColumnAsync(WorkspaceId, column.BoardId, column.Id, deleteTasks: true).WaitCloud();
        return new RowOpResult { Success = true };
    }

    public RowOpResult UpdateColumnIndex(ColumnDto column) => SaveColumn(column);
    public RowOpResult ReorderColumns(int boardId, IReadOnlyList<int> orderedColumnIds)
    {
        apiClient.ReorderColumnsAsync(WorkspaceId, boardId, orderedColumnIds).WaitCloud();

        return new RowOpResult { Success = true };
    }

    private int WorkspaceId => RemoteWorkspaceGuard.RequireCurrentWorkspaceId(workspaceContext);
    private static RowOpResult<T> Success<T>(T entity) => new(entity) { Success = true };
}
