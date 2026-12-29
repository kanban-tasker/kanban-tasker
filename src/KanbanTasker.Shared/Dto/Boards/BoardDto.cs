namespace KanbanTasker.Shared.Dto
{
    /// <summary>
    /// A data transfer object for a kanban board
    /// </summary>
    public class BoardDto
    {
        public int Id { get; set; }
        public int? WorkspaceId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Notes { get; set; } = string.Empty;
        public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
        public DateTimeOffset? ArchivedAt { get; set; }

        public virtual ICollection<TaskDto> Tasks { get; set; } = [];
    }
}
