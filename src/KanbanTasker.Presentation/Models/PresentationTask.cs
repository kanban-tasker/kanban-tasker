using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;
using System;
using System.Collections.ObjectModel;
using System.Linq;

namespace KanbanTasker.Presentation.Models
{
    public partial class PresentationTask : Observable
    {
        private string _title = string.Empty;
        private Uri? _imageUrl;
        private string _colorKey = string.Empty;
        private string _category = string.Empty;
        private long _positionKey;
        private ObservableCollection<string> _tags = [];
        private ObservableCollection<TaskStepDto> _steps = [];
        private string _description = string.Empty;
        private string _dateCreated = string.Empty;
        private string _dueDate = string.Empty;
        private string _timeDue = string.Empty;
        private string _startDate = string.Empty;
        private string _finishDate = string.Empty;
        private string _reminderTime = string.Empty;
        private int _reminderOffsetMinutes = -1;
        private DateTimeOffset? _startAt;
        private DateTimeOffset? _dueAt;
        private DateTimeOffset? _endAt;
        private DateTimeOffset? _finishedAt;
        private bool _isArchived;
        private bool _isTitleCollapsed;
        private string _recurrenceKind = "None";
        private string _recurrenceBehavior = "RegenerateOnComplete";
        private int _recurrenceInterval = 1;
        private string _daysWorkedOn = string.Empty;
        private string _daysSinceCreation = string.Empty;
        private int _id;
        private int _boardId;
        private PresentationBoard? _board;

        public PresentationTask(TaskDto dto)
        {
            CreatedAt = dto.CreatedAt;
            UpdatedAt = dto.UpdatedAt;
            ArchivedAt = dto.ArchivedAt;
            RecurrenceTargetColumn = dto.RecurrenceTargetColumn;
            RecurrenceSourceTaskId = dto.RecurrenceSourceTaskId;
            ID = dto.Id;
            BoardId = dto.BoardId;
            DateCreated = dto.DateCreated;
            _dueAt = TaskDatePresentation.ForEditor(dto.DueAt, dto.StartAt, dto.EndAt);
            DueDate = _dueAt?.ToString("d") ?? dto.DueDate;
            _timeDue = dto.DueAt is null ? dto.TimeDue : TaskDatePresentation.TimeText(dto.DueAt, dto.StartAt, dto.EndAt);
            ReminderOffsetMinutes = dto.ReminderOffsetMinutes;
            ReminderTime = string.IsNullOrWhiteSpace(dto.ReminderTime)
                ? ToReminderLabel(dto.ReminderOffsetMinutes)
                : dto.ReminderTime;
            _startAt = TaskDatePresentation.LocalInstant(dto.StartAt);
            _endAt = TaskDatePresentation.LocalInstant(dto.EndAt);
            StartDate = StartAt?.ToString("d") ?? dto.StartDate;
            FinishDate = EndAt?.ToString("d") ?? dto.FinishDate;
            FinishedAt = dto.FinishedAt;
            Title = dto.Title;
            Description = dto.Description;
            Category = dto.Category;
            PositionKey = dto.PositionKey;
            ColorKey = dto.ColorKey;
            TagDisplay = dto.TagDisplay;
            IsArchived = dto.IsArchived;
            IsTitleCollapsed = dto.IsTitleCollapsed;
            RecurrenceKind = dto.RecurrenceKind;
            RecurrenceBehavior = dto.RecurrenceBehavior;
            RecurrenceInterval = dto.RecurrenceInterval;

            if (!string.IsNullOrEmpty(dto.Tags))
                Tags = new ObservableCollection<string>(dto.Tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            else
                Tags = new ObservableCollection<string>();

            Steps = new ObservableCollection<TaskStepDto>(dto.Steps.OrderBy(step => step.Position));
            SummaryStepCount = dto.CollectionStepCount;
            SummaryCompletedStepCount = dto.CollectionCompletedStepCount;
        }

        public PresentationBoard? Board
        {
            get => _board;
            set => SetProperty(ref _board, value);
        }

        public int ID 
        { 
            get => _id;
            set => SetProperty(ref _id, value);
        }
        
        public int BoardId
        {
            get => _boardId;
            set => SetProperty(ref _boardId, value);
        }

        public string Title 
        { 
            get => _title;
            set => SetProperty(ref _title, value); 
        }

        public string Description 
        { 
            get => _description;
            set => SetProperty(ref _description, value); 
        }

        public string Category 
        { 
            get => _category;
            set => SetProperty(ref _category, value); 
        }

        public long PositionKey
        { 
            get => _positionKey;
            set => SetProperty(ref _positionKey, value);
        }

        public string ColorKey 
        { 
            get => _colorKey;
            set => SetProperty(ref _colorKey, value);
        }

        public ObservableCollection<string> Tags 
        { 
            get => _tags;
            set => SetProperty(ref _tags, value);
        }

        public ObservableCollection<TaskStepDto> Steps
        {
            get => _steps;
            set => SetProperty(ref _steps, value);
        }

        public Uri? ImageURL 
        { 
            get => _imageUrl;
            set => SetProperty(ref _imageUrl, value);
        }

        public string DateCreated
        {
            get => _dateCreated;
            set => SetProperty(ref _dateCreated, value);
        }

        public string DueDate 
        { 
            get => _dueDate;
            set => SetProperty(ref _dueDate, value);
        }

        public string StartDate 
        { 
            get => _startDate;
            set => SetProperty(ref _startDate, value); 
        }

        public string FinishDate 
        { 
            get => _finishDate;
            set => SetProperty(ref _finishDate, value); 
        }

        public string ReminderTime 
        { 
            get => _reminderTime;
            set
            {
                var normalized = string.IsNullOrWhiteSpace(value) ? "None" : value;
                if (SetProperty(ref _reminderTime, normalized))
                {
                    SetProperty(
                        ref _reminderOffsetMinutes,
                        ToReminderOffset(normalized, _reminderOffsetMinutes),
                        nameof(ReminderOffsetMinutes));
                }
            }
        }

        public int ReminderOffsetMinutes
        {
            get => _reminderOffsetMinutes;
            set => SetProperty(ref _reminderOffsetMinutes, value);
        }

        public DateTimeOffset? PickerDueDate
        {
            get => TaskDatePresentation.PickerDate(DueAt);
            set
            {
                // Ignore control echoes to retain the original instant and its precision.
                if (value?.Date == DueAt?.Date) return;
                DueAt = value is { } day ? new DateTimeOffset(day.Date, TimeZoneInfo.Local.GetUtcOffset(day.Date)) : null;
            }
        }

        public TimeSpan? PickerDueTime
        {
            get => TimeSpan.TryParse(TimeDue, out var time) && time >= TimeSpan.Zero && time < TimeSpan.FromDays(1)
                ? time : null;
            set
            {
                if (value != PickerDueTime) TimeDue = value?.ToString(@"hh\:mm") ?? string.Empty;
            }
        }

        public string TimeDue
        { 
            get => _timeDue;
            set
            {
                var normalized = value ?? string.Empty;
                if (!SetDueTimeText(normalized)) return;
                if (string.IsNullOrWhiteSpace(normalized))
                {
                    DueTimeValidationError = string.Empty;
                    if (_dueAt is { } date)
                    {
                        if (StartAt is null && EndAt is null)
                            SetDueInstant(new DateTimeOffset(date.Year, date.Month, date.Day, 0, 0, 0, TimeSpan.Zero));
                        else ApplyDueTimeDraft(date, TimeSpan.Zero);
                    }
                    return;
                }
                if (!TimeSpan.TryParse(normalized, out var selectedTime) || selectedTime < TimeSpan.Zero || selectedTime >= TimeSpan.FromDays(1))
                {
                    DueTimeValidationError = "Choose a valid time between 00:00 and 23:59.";
                    return;
                }
                DueTimeValidationError = string.Empty;
                if (_dueAt is { } dueAt) ApplyDueTimeDraft(dueAt, selectedTime);
            }
        }

        public string DaysWorkedOn 
        { 
            get => _daysWorkedOn;
            set => SetProperty(ref _daysWorkedOn, value); 
        }

        public string DaysSinceCreation 
        { 
            get => _daysSinceCreation;
            set => SetProperty(ref _daysSinceCreation, value); 
        }

        public DateTimeOffset? StartAt
        {
            get => _startAt;
            set
            {
                if (_startAt == value) return;
                SetProperty(ref _startAt, ResolveCalendarDraft(value, out _startTimeValidationError));
            }
        }

        public DateTimeOffset? DueAt
        {
            get => _dueAt;
            set
            {
                if (_dueAt == value) return;
                var normalized = value;
                if (value is { } selectedDate && string.IsNullOrWhiteSpace(_timeDue) && StartAt is null && EndAt is null)
                {
                    DueTimeValidationError = string.Empty;
                    SetDueInstant(new DateTimeOffset(selectedDate.Year, selectedDate.Month, selectedDate.Day, 0, 0, 0, TimeSpan.Zero));
                    return;
                }
                if (!string.IsNullOrWhiteSpace(_timeDue) && (!TimeSpan.TryParse(_timeDue, out var parsedTime)
                    || parsedTime < TimeSpan.Zero || parsedTime >= TimeSpan.FromDays(1)))
                {
                    SetDueInstant(value);
                    DueTimeValidationError = "Choose a valid time between 00:00 and 23:59.";
                    return;
                }
                if (value is { } dueAt && TimeSpan.TryParse(_timeDue, out var selectedTime))
                {
                    if (!TaskDatePresentation.TryResolveLocalTime(dueAt.Date.Add(selectedTime), TimeZoneInfo.Local,
                        out var resolved, out var error))
                    {
                        SetDueInstant(value);
                        DueTimeValidationError = error;
                        return;
                    }
                    normalized = resolved;
                }

                DueTimeValidationError = string.Empty;

                if (SetDueInstant(normalized) && normalized is { } updatedDueAt)
                {
                    SetDueTimeText(updatedDueAt.ToString("HH:mm"));
                }
            }
        }

        public DateTimeOffset? EndAt
        {
            get => _endAt;
            set
            {
                if (_endAt == value) return;
                SetProperty(ref _endAt, ResolveCalendarDraft(value, out _endTimeValidationError));
            }
        }

        public DateTimeOffset? FinishedAt
        {
            get => _finishedAt;
            set => SetProperty(ref _finishedAt, value);
        }

        public bool IsArchived
        {
            get => _isArchived;
            set => SetProperty(ref _isArchived, value);
        }

        public bool IsTitleCollapsed
        {
            get => _isTitleCollapsed;
            set => SetProperty(ref _isTitleCollapsed, value);
        }

        public string RecurrenceKind
        {
            get => _recurrenceKind;
            set => SetProperty(ref _recurrenceKind, value);
        }

        public string RecurrenceBehavior
        {
            get => _recurrenceBehavior;
            set => SetProperty(ref _recurrenceBehavior, value);
        }

        public int RecurrenceInterval
        {
            get => _recurrenceInterval;
            set => SetProperty(ref _recurrenceInterval, Math.Max(1, value));
        }

        public TaskDto ToTaskDTO(bool includeBoard = false)
        {
            if (!string.IsNullOrEmpty(DateValidationError))
                throw new InvalidOperationException(DateValidationError);
            if (!HasCompleteDetails)
                throw new InvalidOperationException("Load complete task details before saving this summary.");

            return new TaskDto
            {
                Id = ID,
                BoardId = BoardId,
                CreatedAt = CreatedAt,
                UpdatedAt = UpdatedAt,
                ArchivedAt = ArchivedAt,
                DateCreated = DateCreated,
                DueDate = DueDate,
                TimeDue = TimeDue,
                ReminderTime = ReminderTime,
                ReminderOffsetMinutes = ReminderOffsetMinutes,
                StartAt = StartAt,
                DueAt = DueAt,
                EndAt = EndAt,
                FinishedAt = FinishedAt,
                StartDate = StartDate,
                FinishDate = FinishDate,
                Title = Title,
                Description = Description,
                Category = Category,
                PositionKey = PositionKey,
                ColorKey = ColorKey,
                Tags = Tags == null ? string.Empty : string.Join(",", Tags),
                TagDisplay = TagDisplay,
                Steps = Steps.ToList(),
                IsArchived = IsArchived,
                IsTitleCollapsed = IsTitleCollapsed,
                RecurrenceKind = RecurrenceKind,
                RecurrenceBehavior = RecurrenceBehavior,
                RecurrenceInterval = RecurrenceInterval,
                RecurrenceTargetColumn = RecurrenceTargetColumn,
                RecurrenceSourceTaskId = RecurrenceSourceTaskId,
                Board = includeBoard ? Board?.ToBoardDTO() : null
            };
        }

        private string _dueTimeValidationError = string.Empty;
        private string _startTimeValidationError = string.Empty;
        private string _endTimeValidationError = string.Empty;
        public string DateValidationError => !string.IsNullOrEmpty(DueTimeValidationError) ? DueTimeValidationError
            : !string.IsNullOrEmpty(_startTimeValidationError) ? "Start date: " + _startTimeValidationError
            : !string.IsNullOrEmpty(_endTimeValidationError) ? "End date: " + _endTimeValidationError : string.Empty;
        public string DueTimeValidationError
        {
            get => _dueTimeValidationError;
            private set => SetProperty(ref _dueTimeValidationError, value);
        }

        private bool SetDueInstant(DateTimeOffset? value)
        {
            // Refreshing metadata can reclassify UTC midnight as a timed instant
            // on a different local day. DateTimeOffset equality ignores the offset.
            if (_dueAt == value && _dueAt?.Offset == value?.Offset) return false;
            _dueAt = value;
            OnPropertyChanged(nameof(DueAt));
            DueDate = value?.ToString("d") ?? string.Empty;
            OnPropertyChanged(nameof(PickerDueDate));
            return true;
        }

        private bool SetDueTimeText(string value)
        {
            if (!SetProperty(ref _timeDue, value, nameof(TimeDue))) return false;
            OnPropertyChanged(nameof(PickerDueTime));
            return true;
        }

        private void ApplyDueTimeDraft(DateTimeOffset date, TimeSpan time)
        {
            if (!TaskDatePresentation.TryResolveLocalTime(date.Date.Add(time), TimeZoneInfo.Local,
                out var resolved, out var error))
            {
                DueTimeValidationError = error;
                return;
            }
            DueTimeValidationError = string.Empty;
            SetDueInstant(resolved);
        }

        private static DateTimeOffset? ResolveCalendarDraft(DateTimeOffset? value, out string error)
        {
            error = string.Empty;
            if (value is null) return null;
            return TaskDatePresentation.TryResolveLocalTime(value.Value.DateTime, TimeZoneInfo.Local,
                out var resolved, out error) ? resolved : value;
        }

        private static int ToReminderOffset(string reminderTime, int existingOffset) =>
            reminderTime switch
            {
                "None" or "" => -1,
                "At Time of Due Date" => 0,
                "5 Minutes Before" => 5,
                "10 Minutes Before" => 10,
                "15 Minutes Before" => 15,
                "1 Hour Before" => 60,
                "2 Hours Before" => 120,
                "1 Day Before" => 1440,
                "2 Days Before" => 2880,
                _ => existingOffset
            };

        private static string ToReminderLabel(int reminderOffsetMinutes) =>
            reminderOffsetMinutes switch
            {
                0 => "At Time of Due Date",
                5 => "5 Minutes Before",
                10 => "10 Minutes Before",
                15 => "15 Minutes Before",
                60 => "1 Hour Before",
                120 => "2 Hours Before",
                1440 => "1 Day Before",
                2880 => "2 Days Before",
                _ => "None"
            };
    }
}
