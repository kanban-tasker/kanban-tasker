namespace KanbanTasker.Shared.Dto
{
    public class TaskDependencyDto
    {
        public int Id { get; set; }
        public int BlockingTaskId { get; set; }
        public int BlockedTaskId { get; set; }
        public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
        public virtual TaskDto? BlockingTask { get; set; }
        public virtual TaskDto? BlockedTask { get; set; }
    }
}
