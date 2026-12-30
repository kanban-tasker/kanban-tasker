using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Base;

namespace KanbanTasker.Presentation.Models;

public sealed class ListItemCard : Observable
{
    public const int MaximumVisibleTags = 3;
    public const string FallbackTagColorHex = "#E7F0FF";

    private IReadOnlyList<KanbanTagChip> _displayTagChips = [];
    private bool _areAllTagsShown;

    public ListItemCard(
        TaskListItemDto item,
        IReadOnlyDictionary<string, string>? tagColors = null,
        string? dueGroupName = null)
    {
        Item = item;
        TagExpansionCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(ToggleTagExpansion);
        DueLabel = FormatDueLabel(item.DueAt, dueGroupName, item.IsCompleted);
        TagChips = ParseTags(item.Tags)
            .Select(name => new KanbanTagChip
            {
                Name = name,
                ColorHex = item.TagDisplay is { } display
                    ? display.FirstOrDefault(entry => entry.RawName == name)?.ColorHex ?? FallbackTagColorHex
                    : tagColors?.GetValueOrDefault(name) ?? FallbackTagColorHex,
                ToolTipText = name
            })
            .ToList();
        DisplayTagChips = CreateDisplayTagChips(
            TagChips,
            areAllTagsShown: false,
            expansionCommand: TagExpansionCommand);
    }

    public TaskListItemDto Item { get; }

    public string DueLabel { get; }

    public IReadOnlyList<KanbanTagChip> TagChips { get; }

    public IReadOnlyList<KanbanTagChip> DisplayTagChips
    {
        get => _displayTagChips;
        private set => SetProperty(ref _displayTagChips, value);
    }

    public IRelayCommand TagExpansionCommand { get; }

    public bool HasTags => TagChips.Count > 0;

    public bool HasDueDate => Item.DueAt.HasValue;

    public bool HasRecurrence =>
        !string.IsNullOrWhiteSpace(Item.RecurrenceKind)
        && !string.Equals(Item.RecurrenceKind.Trim(), "None", StringComparison.OrdinalIgnoreCase);

    public bool HasMetadata => HasDueDate || HasRecurrence;

    public int HiddenTagCount => Math.Max(0, TagChips.Count - MaximumVisibleTags);

    public bool AreAllTagsShown
    {
        get => _areAllTagsShown;
        private set => SetProperty(ref _areAllTagsShown, value);
    }

    internal bool CanReuseFor(ListItemCard next)
    {
        // Catalog colors and relative due labels can change without replacing the paged DTO.
        if (!ReferenceEquals(Item, next.Item) || DueLabel != next.DueLabel || TagChips.Count != next.TagChips.Count)
            return false;

        for (var i = 0; i < TagChips.Count; i++)
        {
            if (TagChips[i].Name != next.TagChips[i].Name || TagChips[i].ColorHex != next.TagChips[i].ColorHex)
                return false;
        }
        return true;
    }

    public void ToggleTagExpansion()
    {
        if (HiddenTagCount == 0)
        {
            return;
        }

        AreAllTagsShown = !AreAllTagsShown;
        DisplayTagChips = CreateDisplayTagChips(
            TagChips,
            AreAllTagsShown,
            TagExpansionCommand);
    }

    private static string FormatDueLabel(
        DateTimeOffset? dueAt,
        string? dueGroupName,
        bool isCompleted)
    {
        if (dueAt is not { } value)
        {
            return string.Empty;
        }

        var localDue = value.ToLocalTime();
        var dueDate = localDue.Date;
        var today = DateTime.Today;
        var dateLabel = dueDate == today
            ? "Due today"
            : dueDate == today.AddDays(1)
                ? "Due tomorrow"
                : dueDate < today &&
                  !isCompleted &&
                  (string.IsNullOrWhiteSpace(dueGroupName) || dueGroupName == "Manual order")
                    ? $"Past due · {localDue:MMM d}"
                    : $"Due {localDue:MMM d}";

        return $"{dateLabel} · {localDue:t}";
    }

    private static IReadOnlyList<KanbanTagChip> CreateDisplayTagChips(
        IReadOnlyList<KanbanTagChip> tags,
        bool areAllTagsShown,
        IRelayCommand expansionCommand)
    {
        if (tags.Count <= MaximumVisibleTags)
        {
            return tags;
        }

        var visible = (areAllTagsShown ? tags : tags.Take(MaximumVisibleTags)).ToList();
        var hidden = tags.Skip(MaximumVisibleTags).ToList();
        visible.Add(new KanbanTagChip
        {
            Name = areAllTagsShown ? "Show less" : $"+{hidden.Count} more",
            ColorHex = FallbackTagColorHex,
            ToolTipText = areAllTagsShown
                ? "Collapse the tag list"
                : $"Show {hidden.Count} more tag{(hidden.Count == 1 ? string.Empty : "s")}",
            IsExpansionControl = true,
            Command = expansionCommand
        });
        return visible;
    }

    private static IEnumerable<string> ParseTags(string? tags) =>
        string.IsNullOrWhiteSpace(tags)
            ? []
            : tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(name => name.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase);
}
