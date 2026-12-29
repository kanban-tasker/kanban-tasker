namespace KanbanTasker.Application.Feedback;

public sealed class FeedbackSubmissionException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
