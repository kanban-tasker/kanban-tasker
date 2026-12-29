namespace KanbanTasker.Application.Feedback;

public interface IFeedbackImageProcessor
{
    Task<ProcessedFeedbackImage> ProcessAsync(
        Stream input,
        long maxEncodedBytes,
        CancellationToken cancellationToken = default);
}

public sealed record ProcessedFeedbackImage(
    byte[] Content,
    string ContentType,
    int Width,
    int Height,
    string Sha256);
