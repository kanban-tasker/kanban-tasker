using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Feedback;

public interface IFeedbackSubmissionWorkflow
{
    Task<FeedbackScreenshotConfigDto> GetConfigAsync(CancellationToken cancellationToken);
    Task<FeedbackSubmissionDto> CreateAsync(CreateFeedbackSubmissionRequestDto request, CancellationToken cancellationToken);
    Task<UserFeedbackDto> CompleteAsync(long feedbackId, CancellationToken cancellationToken);
    Task CancelAsync(long feedbackId, CancellationToken cancellationToken);
    Task<FeedbackScreenshotDownloadLinkDto> CreateAdminDownloadLinkAsync(long feedbackId, long attachmentId, CancellationToken cancellationToken);
    Task<int> CleanupAsync(CancellationToken cancellationToken);
    Task<int> RecoverMissingSupportEmailsAsync(CancellationToken cancellationToken);
}
