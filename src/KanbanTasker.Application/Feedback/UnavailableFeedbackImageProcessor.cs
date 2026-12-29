namespace KanbanTasker.Application.Feedback;

internal sealed class UnavailableFeedbackImageProcessor : IFeedbackImageProcessor
{
    public Task<ProcessedFeedbackImage> ProcessAsync(
        Stream source,
        long maxEncodedBytes,
        CancellationToken cancellationToken = default) =>
        throw new FeedbackSubmissionException("feedback_images_unavailable", "Screenshot processing is not available.");
}
