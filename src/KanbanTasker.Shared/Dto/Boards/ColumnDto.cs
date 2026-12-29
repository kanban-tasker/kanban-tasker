namespace KanbanTasker.Shared.Dto
{
    /// <summary>
    /// A data transfer object for column data
    /// </summary>
    public class ColumnDto
    {
        public int Id { get; set; }
        public int BoardId { get; set; }
        public string ColumnName { get; set; } = string.Empty;
        public int Position { get; set; }
        public int MaxTaskLimit { get; set; }
        public double Width { get; set; } = 260;
        public string ColorHex { get; set; } = string.Empty;
        public bool IsArchive { get; set; }
        public bool IsCompleted { get; set; }
        public bool IsFuture { get; set; }
    }
}
