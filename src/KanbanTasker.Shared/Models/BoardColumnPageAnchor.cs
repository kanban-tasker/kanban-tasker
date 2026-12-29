namespace KanbanTasker.Shared.Models;

/// <summary>An explicit bounded window beginning at one authorized configured column or orphan group.</summary>
public sealed record BoardColumnPageAnchor(int? AnchorColumnId = null, string? AnchorGroupKey = null);
