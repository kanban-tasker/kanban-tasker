namespace KanbanTasker.Shared.Dto
{
    public class TaskStepDto
    {
        public int Id { get; set; }
        public int TaskId { get; set; }
        public string Title { get; set; } = string.Empty;
        public bool IsComplete { get; set; }
        public int Position { get; set; }
        public DateTimeOffset? CompletedAt { get; set; }
        public virtual TaskDto? Task { get; set; }
    }
}
