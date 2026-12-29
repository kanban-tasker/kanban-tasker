using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Feedback;

public interface IUserFeedbackService
{
    Task<FeedbackScreenshotConfigDto> GetConfigAsync(CancellationToken cancellationToken = default);

    Task<FeedbackSubmissionDto> CreateSubmissionAsync(
        CreateFeedbackSubmissionRequestDto request,
        CancellationToken cancellationToken = default);

    Task<UserFeedbackDto> CompleteSubmissionAsync(long feedbackId, CancellationToken cancellationToken = default);

    Task CancelSubmissionAsync(long feedbackId, CancellationToken cancellationToken = default);

    Task<FeedbackScreenshotDownloadLinkDto> CreateAdminAttachmentDownloadLinkAsync(
        long feedbackId,
        long attachmentId,
        CancellationToken cancellationToken = default);

    Task<int> CleanupScreenshotsAsync(CancellationToken cancellationToken = default);

    Task<int> RecoverMissingSupportEmailsAsync(CancellationToken cancellationToken = default);

    Task<UserFeedbackDto> SubmitAsync(SubmitUserFeedbackRequestDto request, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<UserFeedbackDto>> GetAdminListAsync(
        string? status = null,
        string? category = null,
        int? limit = null,
        CancellationToken cancellationToken = default);

    Task<UserFeedbackDto> GetAdminDetailAsync(long feedbackId, CancellationToken cancellationToken = default);

    Task<UserFeedbackDto> UpdateStatusAsync(
        long feedbackId,
        UpdateUserFeedbackStatusRequestDto request,
        CancellationToken cancellationToken = default);
}
