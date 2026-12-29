using System.Collections.Generic;
using System;
using KanbanTasker.Shared.Base;

namespace KanbanTasker.Presentation.Models
{
    public class KanbanTaskCard : Observable
    {
        private string _category = string.Empty;
        private string _indicatorColorKey = string.Empty;
        private int _completedStepCount;
        private int _stepCount;
        private bool _isOpenInEditor;
        private IReadOnlyList<KanbanTagChip> _tagChips = [];
        private IReadOnlyList<KanbanStepPreview> _stepPreview = [];

        public string Id { get; set; } = string.Empty;

        public string Title { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;

        public string Category
        {
            get => _category;
            set => SetProperty(ref _category, value);
        }

        public string IndicatorColorKey
        {
            get => _indicatorColorKey;
            set
            {
                if (SetProperty(ref _indicatorColorKey, value))
                {
                    OnPropertyChanged(nameof(PriorityLabel));
                    OnPropertyChanged(nameof(HasPriority));
                    OnPropertyChanged(nameof(PrioritySortRank));
                }
            }
        }

        public IReadOnlyList<string> Tags { get; set; } = [];

        public IReadOnlyList<KanbanTagChip> TagChips
        {
            get => _tagChips;
            set
            {
                if (SetProperty(ref _tagChips, value)) OnPropertyChanged(nameof(HasTags));
            }
        }

        public DateTimeOffset? DueAt { get; set; }
        public DateTimeOffset? StartAt { get; set; }
        public DateTimeOffset? EndAt { get; set; }

        public int StepCount
        {
            get => _stepCount;
            set
            {
                if (!SetProperty(ref _stepCount, value)) return;
                HiddenStepCount = Math.Max(0, value - 3);
                OnPropertyChanged(nameof(StepText));
                OnPropertyChanged(nameof(HasStepSummary));
                OnPropertyChanged(nameof(HasFooter));
                OnPropertyChanged(nameof(HasHiddenSteps));
                OnPropertyChanged(nameof(HiddenStepText));
            }
        }

        public BoardCardChecklist? Checklist { get; set; }

        public int CompletedStepCount
        {
            get => _completedStepCount;
            set
            {
                if (SetProperty(ref _completedStepCount, value))
                {
                    OnPropertyChanged(nameof(StepText));
                }
            }
        }

        public int HiddenStepCount { get; set; }

        public IReadOnlyList<KanbanStepPreview> StepPreview
        {
            get => _stepPreview;
            set { if (SetProperty(ref _stepPreview, value)) OnPropertyChanged(nameof(HasStepPreview)); }
        }

        public int AttachmentCount { get; set; }

        public bool IsArchived { get; set; }

        public string BoardName { get; set; } = string.Empty;

        public bool IsOpenInEditor
        {
            get => _isOpenInEditor;
            set => SetProperty(ref _isOpenInEditor, value);
        }

        public string PriorityLabel => string.IsNullOrWhiteSpace(IndicatorColorKey) ? "None" : IndicatorColorKey;

        public bool HasPriority => IndicatorColorKey is "Critical" or "High" or "Medium" or "Low";

        public int PrioritySortRank => IndicatorColorKey switch
        {
            "Critical" => 0,
            "High" => 1,
            "Medium" => 2,
            "Low" => 3,
            "None" => 4,
            _ => 5
        };

        public string DueText => TaskDatePresentation.Format(DueAt, StartAt, EndAt, "MMM d", "MMM d, h:mm tt");

        public long DueSortTicks => DueAt?.ToUniversalTime().Ticks ?? long.MaxValue;

        public string StepText => StepCount == 0 ? string.Empty : $"{CompletedStepCount}/{StepCount}";

        public string HiddenStepText => HiddenStepCount <= 0 ? string.Empty : $"+{HiddenStepCount} more";

        public bool HasDescription => !string.IsNullOrWhiteSpace(Description);

        public bool HasStepPreview => StepPreview.Count > 0;

        public bool HasHiddenSteps => HiddenStepCount > 0;

        public bool HasTags => TagChips.Count > 0;

        public bool HasDueDate => DueAt.HasValue;

        public bool HasStepSummary => StepCount > 0;

        public bool HasFooter => HasDueDate || HasStepSummary;
    }
}
