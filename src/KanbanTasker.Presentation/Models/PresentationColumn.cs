using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;
using System;
using System.Collections.Generic;
using System.Linq;

namespace KanbanTasker.Presentation.Models
{
    /// <summary>
    ///  A presentation model of a ColumnDTO, which
    ///  represents a column within a board.
    /// </summary>
    public class PresentationColumn : Observable
    {
        private int _id;
        private int _boardId;
        private string _columName = string.Empty;
        private int _position;
        private int _maxTaskLimit;
        private double _width = 260;

        public PresentationColumn(ColumnDto columnDto)
        {
            Id = columnDto.Id;
            BoardId = columnDto.BoardId;
            ColumnName = columnDto.ColumnName;
            Position = columnDto.Position;
            MaxTaskLimit = columnDto.MaxTaskLimit;
            Width = columnDto.Width <= 0 ? 260 : columnDto.Width;
        }

        public int Id
        {
            get => _id;
            set => SetProperty(ref _id, value);
        }

        public int BoardId
        {
            get => _boardId;
            set => SetProperty(ref _boardId, value);
        }

        public string ColumnName
        {
            get => _columName;
            set => SetProperty(ref _columName, value);
        }

        public int Position
        {
            get => _position;
            set => SetProperty(ref _position, value);
        }

        public int MaxTaskLimit
        {
            get => _maxTaskLimit;
            set => SetProperty(ref _maxTaskLimit, value);
        }

        public double Width
        {
            get => _width;
            set => SetProperty(ref _width, value);
        }

        public ColumnDto ToColumnDTO()
        {
            return new ColumnDto
            {
                Id = Id,
                BoardId = BoardId,
                ColumnName = ColumnName,
                Position = Position,
                MaxTaskLimit = MaxTaskLimit,
                Width = Width
            };
        }
    }
}
