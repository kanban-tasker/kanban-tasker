using KanbanTasker.Shared.Services;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Api.Client;
using KanbanTasker.DataAccess.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed class ModeAwareBoardServices(
    EfBoardServices local,
    RemoteBoardServices cloud,
    IWorkspaceDataModeService dataMode) : IBoardServices, KanbanTasker.Presentation.Services.IClientLocalBoardScopeFactory
{
    public IBoardServices CaptureLocalWorkspace(int workspaceId)
    {
        if (dataMode.IsCloudMode) throw new OperationCanceledException("The workspace data mode changed.");
        return local.ForWorkspace(workspaceId);
    }

    private IBoardServices Current => dataMode.IsCloudMode ? cloud : local;

    public RowOpResult<BoardDto> SaveBoard(BoardDto board) => Current.SaveBoard(board);
    public RowOpResult DeleteBoard(int boardId) => Current.DeleteBoard(boardId);
    public RowOpResult DeleteBoards(IReadOnlyList<int> boardIds) => Current.DeleteBoards(boardIds);
    public List<BoardDto> GetBoards() => Current.GetBoards();
    public RowOpResult<BoardDto> ValidateBoard(RowOpResult<BoardDto> result) => Current.ValidateBoard(result);
    public RowOpResult CreateColumns(int boardId) => Current.CreateColumns(boardId);
    public RowOpResult<ColumnDto> SaveColumn(ColumnDto column) => Current.SaveColumn(column);
    public List<ColumnDto> GetColumns(int boardId) => Current.GetColumns(boardId);
    public ColumnDto CreateColumn(ColumnDto column) => Current.CreateColumn(column);
    public RowOpResult DeleteColumn(ColumnDto column) => Current.DeleteColumn(column);
    public RowOpResult UpdateColumnIndex(ColumnDto column) => Current.UpdateColumnIndex(column);
    public RowOpResult ReorderColumns(int boardId, IReadOnlyList<int> orderedColumnIds) => Current.ReorderColumns(boardId, orderedColumnIds);
}


