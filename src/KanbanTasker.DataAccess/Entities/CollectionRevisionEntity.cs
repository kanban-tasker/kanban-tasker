namespace KanbanTasker.DataAccess.Entities;

/// <summary>Database-owned revision; writers update this through migration-installed triggers.</summary>
public sealed class CollectionRevisionEntity
{
    public string Scope { get; set; } = string.Empty;

    public long Revision { get; set; }
}
