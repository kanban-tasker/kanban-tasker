namespace KanbanTasker.Shared.Dto;

/// <summary>Adjacent neighbors in the complete checklist, excluding the moving step.</summary>
public sealed class TaskStepPositionRequestDto
{
    public int? BeforeStepId { get; set; }
    public int? AfterStepId { get; set; }
    /// <summary>-1 moves up and 1 down in the complete order. Cannot accompany neighbors.</summary>
    public int? Direction { get; set; }
    public string CollectionVersion { get; set; } = string.Empty;
}

public sealed record TaskStepPositionResultDto(TaskStepDto Step, string CollectionVersion);
