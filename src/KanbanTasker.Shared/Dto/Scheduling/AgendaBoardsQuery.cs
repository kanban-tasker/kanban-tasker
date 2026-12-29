using KanbanTasker.Shared.Enums;

namespace KanbanTasker.Shared.Dto;

public sealed class AgendaBoardsQuery
{
    public AgendaScope Scope { get; set; } = AgendaScope.Current;
    public int? WorkspaceId { get; set; }
    [System.ComponentModel.DataAnnotations.DisplayFormat(ConvertEmptyStringToNull = false)]
    public string Query { get; set; } = string.Empty;
    public AgendaGroupPolicy Policy { get; set; }
    public AgendaBoardLabelStyle BoardLabelStyle { get; set; }
    public string? CollectionVersion { get; set; }
    /// <summary>Inclusive authorized board seek under the matching collection version; retain on continuation.</summary>
    public int? AnchorBoardId { get; set; }
    /// <summary>Exclusive authorized board seek returning nearest predecessors in display order.</summary>
    public int? BeforeBoardId { get; set; }
}
