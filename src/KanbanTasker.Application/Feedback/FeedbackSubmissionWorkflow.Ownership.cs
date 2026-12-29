using System.Buffers;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KanbanTasker.Application.Feedback;

internal sealed partial class FeedbackSubmissionWorkflow
{
    private async Task<UserFeedbackDto> RunFinalizationWithOwnershipAsync(UserFeedbackEntity feedback,
        int userProfileId, Guid token, DateTimeOffset now, CancellationToken cancellationToken)
    {
        using var processing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var renewal = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var renewing = MaintainFinalizationAsync(feedback.Id, token, processing, renewal.Token);
        try
        {
            return await FinalizeClaimedAsync(feedback, userProfileId, token, now, processing.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && processing.IsCancellationRequested)
        {
            throw new FeedbackSubmissionException("feedback_submission_in_progress", "This feedback finalization claim is no longer active. Please retry.");
        }
        finally
        {
            await renewal.CancelAsync();
            await renewing;
        }
    }

    private async Task MaintainFinalizationAsync(long feedbackId, Guid token,
        CancellationTokenSource processing, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
                await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
                db.Database.SetCommandTimeout(5);
                if (await FeedbackFinalizationOwnership.RenewAsync(db, feedbackId, token, cancellationToken) != 1)
                {
                    await processing.CancelAsync();
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Completion or shutdown ends renewal, without changing another attempt.
        }
        catch (Exception exception)
        {
            logger.LogWarning("Feedback renewal failed. FeedbackId={FeedbackId}; ErrorType={ErrorType}", feedbackId, exception.GetType().Name);
            await processing.CancelAsync();
        }
    }

    private static async Task CopyBoundedImageAsync(Stream source, Stream destination, long maximumBytes, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        long total = 0;
        try
        {
            while (true)
            {
                var count = await source.ReadAsync(buffer.AsMemory(), cancellationToken);
                if (count == 0) return;
                if (count > maximumBytes - total)
                {
                    throw new FeedbackSubmissionException("feedback_image_too_large", "A screenshot exceeds the configured size limit.");
                }
                total += count;
                await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }
}
