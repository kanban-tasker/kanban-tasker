namespace KanbanTasker.Application.Feedback;

public sealed class FeedbackThrottledException(string message) : InvalidOperationException(message);
