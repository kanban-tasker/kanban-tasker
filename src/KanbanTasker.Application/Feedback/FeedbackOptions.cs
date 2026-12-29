namespace KanbanTasker.Application.Feedback;

public sealed class FeedbackOptions
{
    public string SupportEmail { get; set; } = "support@example.invalid";
    public int MaxSubmissionsPerHour { get; set; } = 10;
    public ScreenshotOptions Screenshots { get; set; } = new();

    public sealed class ScreenshotOptions
    {
        public bool Enabled { get; set; } = true;
        public int MaxImages { get; set; } = 3;
        public long MaxImageSizeBytes { get; set; } = 5_242_880;
        public long MaxTotalSizeBytes { get; set; } = 15_728_640;
        public int UploadSasMinutes { get; set; } = 15;
        public int EmailSasHours { get; set; } = 168;
        public int RetentionDays { get; set; } = 90;
        public int CleanupIntervalMinutes { get; set; } = 15;
        public int CleanupBatchSize { get; set; } = 50;
    }
}
