using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace KanbanTasker.Presentation.Models
{
    public class PresentationBoard : Observable
    {
        private int _id;
        private int? _workspaceId;
        private string _name = string.Empty;
        private string _notes = string.Empty;
        private ObservableCollection<PresentationTask> _tasks = [];
        private ObservableCollection<string> _tagsCollection = [];

        public bool HasCompleteDetails { get; } = true;

        public PresentationBoard(BoardSummaryDto summary)
        {
            ID = summary.Id;
            WorkspaceId = summary.WorkspaceId;
            Name = summary.Name;
            HasCompleteDetails = false;
        }

        public PresentationBoard(BoardDto dto)
        {
            ID = dto.Id;
            WorkspaceId = dto.WorkspaceId;
            Name = dto.Name;
            Notes = dto.Notes;
            var tasks = dto.Tasks?
                .OrderBy(task => task.PositionKey)
                .ThenBy(task => task.Id)
                .Select(task => new PresentationTask(task))
                .ToList() ?? [];

            foreach (var task in tasks)
            {
                task.Board = this;
            }

            Tasks = new ObservableCollection<PresentationTask>(tasks);
            TagsCollection = new ObservableCollection<string>(
                Tasks.SelectMany(task => task.Tags).Where(tag => !string.IsNullOrWhiteSpace(tag)).Distinct());
        }

        /// <summary>
        /// The board ID
        /// </summary>
        public int ID
        {
            get => _id;
            set => SetProperty(ref _id, value);
        }

        public int? WorkspaceId
        {
            get => _workspaceId;
            set => SetProperty(ref _workspaceId, value);
        }

        /// <summary>
        /// Name of the kanban board
        /// </summary>
        public string Name
        {
            get => _name;
            set
            {
                if (SetProperty(ref _name, value))
                {
                    OnPropertyChanged(nameof(DisplayName));
                }
            }
        }

        public string DisplayName => BoardInputPolicy.GetDisplayName(Name);

        /// <summary>
        /// A description of the board
        /// </summary>
        public string Notes
        {
            get => _notes;
            set
            {
                if (SetProperty(ref _notes, value))
                {
                    OnPropertyChanged(nameof(HasNotes));
                }
            }
        }

        public bool HasNotes => !string.IsNullOrWhiteSpace(Notes);

        /// <summary>
        /// A collection of tasks pertaining to a board's instance
        /// </summary>
        public ObservableCollection<PresentationTask> Tasks
        {
            get => _tasks;
            set => SetProperty(ref _tasks, value);
        }

        /// <summary>
        /// A collection of tags for a task available to this board
        /// </summary>
        public ObservableCollection<string> TagsCollection 
        { 
            get => _tagsCollection;
            set => SetProperty(ref _tagsCollection, value);
        }

        public BoardDto ToBoardDTO()
        {
            if (!HasCompleteDetails)
                throw new InvalidOperationException("Load the complete board details before saving a discovery summary.");

            return new BoardDto
            {
                Id = ID,
                WorkspaceId = WorkspaceId,
                Name = Name,
                Notes = Notes,
                Tasks = Tasks.Select(task => task.ToTaskDTO(includeBoard: false)).ToList()
            };
        }
    }
}
