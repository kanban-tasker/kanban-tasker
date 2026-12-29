using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Email;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Application.Feedback;

internal sealed partial class FeedbackSubmissionWorkflow(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IWorkspaceProvisioningService workspaceProvisioningService,
    IBillingGateway billingGateway,
    IAttachmentStorage attachmentStorage,
    IAttachmentBlobDeletionQueue deletionQueue,
    IFeedbackImageProcessor imageProcessor,
    ITransactionalEmailOutbox emailOutbox,
    TimeProvider timeProvider,
    IOptions<FeedbackOptions> options,
    ILogger<FeedbackSubmissionWorkflow> logger) : IFeedbackSubmissionWorkflow
{
    private const string Pending = "pending";
    private const string Finalizing = "finalizing";
    private const string Completed = "completed";
    private const string Canceled = "canceled";
    private const string Failed = "failed";
    private const string Ready = "ready";
    private const string Expired = "expired";
    private static readonly string[] AcceptedContentTypes = ["image/png", "image/jpeg", "image/webp"];

    public Task<FeedbackScreenshotConfigDto> GetConfigAsync(CancellationToken cancellationToken)
    {
        var configured = options.Value.Screenshots;
        var available = configured.Enabled && attachmentStorage.IsConfigured;
        return Task.FromResult(new FeedbackScreenshotConfigDto
        {
            Enabled = configured.Enabled,
            Available = available,
            MaxImages = Math.Clamp(configured.MaxImages, 0, 3),
            MaxImageSizeBytes = Math.Max(1, configured.MaxImageSizeBytes),
            MaxTotalSizeBytes = Math.Max(1, configured.MaxTotalSizeBytes),
            AcceptedContentTypes = AcceptedContentTypes
        });
    }

    public async Task<FeedbackSubmissionDto> CreateAsync(
        CreateFeedbackSubmissionRequestDto request,
        CancellationToken cancellationToken)
    {
        if (request.ClientSubmissionId == Guid.Empty)
        {
            throw new FeedbackSubmissionException("invalid_feedback_submission", "A client submission ID is required.");
        }

        var normalized = NormalizeRequest(request);
        var descriptors = NormalizeDescriptors(request.Screenshots);
        var submissionHash = ComputeSubmissionHash(normalized, descriptors);
        var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
        var now = timeProvider.GetUtcNow();

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var existing = await db.UserFeedback
            .Include(item => item.Attachments)
            .SingleOrDefaultAsync(
                item => item.UserProfileId == userProfileId && item.ClientSubmissionId == request.ClientSubmissionId,
                cancellationToken);
        if (existing != null)
        {
            EnsureSameSubmission(existing, submissionHash);
            return await BuildSubmissionAsync(existing, db, cancellationToken);
        }

        await EnsureWorkspaceAccessAsync(db, userProfileId, normalized.WorkspaceId, cancellationToken);
        var profile = await db.UserProfiles.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == userProfileId, cancellationToken)
            ?? throw new KeyNotFoundException("User profile not found.");

        if (descriptors.Count > 0 && !await AreScreenshotsAvailableAsync(cancellationToken))
        {
            throw new FeedbackSubmissionException("feedback_images_unavailable", "Screenshot uploads are temporarily unavailable. You can remove the screenshots and send text-only feedback.");
        }

        var entity = new UserFeedbackEntity
        {
            UserProfileId = userProfileId,
            WorkspaceId = normalized.WorkspaceId,
            Category = normalized.Category,
            Message = normalized.Message,
            CanContact = normalized.CanContact,
            ContactEmail = NormalizeOptional(profile.Email, 320),
            DisplayName = NormalizeOptional(profile.DisplayName, 220),
            ClientKind = normalized.ClientKind,
            AppVersion = normalized.AppVersion,
            PageOrView = normalized.PageOrView,
            OsOrBrowser = normalized.OsOrBrowser,
            PlanCode = await ResolvePlanCodeAsync(userProfileId, cancellationToken),
            Status = "new",
            ClientSubmissionId = request.ClientSubmissionId,
            SubmissionHash = submissionHash,
            SubmissionState = Pending,
            MetadataJson = BuildMetadataJson(profile, normalized),
            CreatedAt = now,
            UpdatedAt = now
        };
        // Provider reads above stay outside the account lock. Recheck identity,
        // authorization and quota inside the transaction that accepts the work.
        await using var creationTransaction = await ProfileMutationLock.BeginAsync(db, userProfileId, cancellationToken);
        await Account.AccountDeletionMutationAdmission.RequireActiveActorAsync(db, userProfileId, cancellationToken);
        var accepted = await db.UserFeedback.Include(item => item.Attachments)
            .SingleOrDefaultAsync(item => item.UserProfileId == userProfileId &&
                item.ClientSubmissionId == request.ClientSubmissionId, cancellationToken);
        if (accepted != null)
        {
            EnsureSameSubmission(accepted, submissionHash);
            await creationTransaction.CommitAsync(cancellationToken);
            return await BuildSubmissionAsync(accepted, db, cancellationToken);
        }

        await EnsureWorkspaceAccessAsync(db, userProfileId, normalized.WorkspaceId, cancellationToken);
        now = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, cancellationToken));
        await EnforceRateLimitAsync(db, userProfileId, now, cancellationToken);
        entity.CreatedAt = now;
        entity.UpdatedAt = now;
        db.UserFeedback.Add(entity);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            await creationTransaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            var concurrentlyCreated = await db.UserFeedback
                .Include(item => item.Attachments)
                .SingleOrDefaultAsync(
                    item => item.UserProfileId == userProfileId &&
                        item.ClientSubmissionId == request.ClientSubmissionId,
                    cancellationToken);
            if (concurrentlyCreated == null)
            {
                throw;
            }

            EnsureSameSubmission(concurrentlyCreated, submissionHash);
            return await BuildSubmissionAsync(concurrentlyCreated, db, cancellationToken);
        }

        var uploadExpiresAt = now.AddMinutes(Math.Clamp(options.Value.Screenshots.UploadSasMinutes, 1, 60));
        var retentionExpiresAt = now.AddDays(Math.Clamp(options.Value.Screenshots.RetentionDays, 1, 3650));
        foreach (var descriptor in descriptors)
        {
            entity.Attachments.Add(new UserFeedbackAttachmentEntity
            {
                ClientAttachmentId = descriptor.ClientAttachmentId,
                DisplayOrder = descriptor.DisplayOrder,
                FileName = descriptor.FileName,
                BlobName = $"feedback/{userProfileId}/{entity.Id}/{Guid.NewGuid():N}",
                ContentType = descriptor.ContentType,
                SizeBytes = descriptor.SizeBytes,
                Sha256 = descriptor.Sha256,
                UploadState = Pending,
                UploadExpiresAt = uploadExpiresAt,
                RetentionExpiresAt = retentionExpiresAt,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        if (descriptors.Count == 0)
        {
            entity.SubmissionState = Completed;
            entity.CompletedAt = now;
            await emailOutbox.AddOnceAsync(
                db,
                FeedbackSupportEmailRequestFactory.Create(entity, options.Value.SupportEmail),
                cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await creationTransaction.CommitAsync(cancellationToken);
            return ToSubmissionDto(entity, []);
        }

        await db.SaveChangesAsync(cancellationToken);
        await creationTransaction.CommitAsync(cancellationToken);
        try
        {
            return await BuildSubmissionAsync(entity, db, cancellationToken);
        }
        catch (Exception ex) when (ex is not FeedbackSubmissionException)
        {
            logger.LogWarning(ex, "Feedback screenshot upload sessions could not be created. FeedbackId={FeedbackId}", entity.Id);
            throw new FeedbackSubmissionException("feedback_images_unavailable", "Screenshot uploads are temporarily unavailable. Please try again or remove the screenshots.");
        }
    }

    public async Task<UserFeedbackDto> CompleteAsync(long feedbackId, CancellationToken cancellationToken)
    {
        var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
        var now = timeProvider.GetUtcNow();
        await using var readDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var feedback = await readDb.UserFeedback.AsNoTracking().Include(item => item.Attachments)
            .SingleOrDefaultAsync(item => item.Id == feedbackId && item.UserProfileId == userProfileId, cancellationToken)
            ?? throw new KeyNotFoundException("Feedback not found.");

        if (feedback.SubmissionState == Completed)
        {
            await emailOutbox.EnqueueOnceAsync(
                FeedbackSupportEmailRequestFactory.Create(feedback, options.Value.SupportEmail),
                cancellationToken);
            return ToFeedbackDto(feedback);
        }

        if (feedback.SubmissionState is Canceled or Failed)
        {
            throw new FeedbackSubmissionException("feedback_submission_closed", "This feedback submission can no longer be completed.");
        }

        if (feedback.Attachments.Any(item => item.UploadExpiresAt < now))
        {
            throw new FeedbackSubmissionException("feedback_upload_expired", "The screenshot upload session expired. Please submit the feedback again.");
        }

        var token = Guid.NewGuid();
        try
        {
            feedback = await ClaimFinalizationAsync(feedbackId, userProfileId, token, now, cancellationToken);
        }
        catch (FeedbackSubmissionException ex) when (ex.Code == "feedback_submission_closed")
        {
            await using var replayDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var completed = await replayDb.UserFeedback.AsNoTracking().Include(item => item.Attachments)
                .SingleOrDefaultAsync(item => item.Id == feedbackId && item.UserProfileId == userProfileId, cancellationToken);
            if (completed?.SubmissionState != Completed) throw;

            await emailOutbox.EnqueueOnceAsync(
                FeedbackSupportEmailRequestFactory.Create(completed, options.Value.SupportEmail),
                cancellationToken);
            return ToFeedbackDto(completed);
        }
        return await RunFinalizationWithOwnershipAsync(feedback, userProfileId, token, now, cancellationToken);
    }

    private async Task<UserFeedbackDto> FinalizeClaimedAsync(UserFeedbackEntity feedback, int userProfileId,
        Guid token, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var feedbackId = feedback.Id;
        var processedAttachments = new List<ProcessedAttachment>();
        try
        {
            foreach (var attachment in feedback.Attachments.OrderBy(item => item.DisplayOrder))
            {
                if (attachment.UploadState == Ready) continue;

                await EnsureClaimOwnedAsync(feedbackId, token, cancellationToken);
                var properties = await attachmentStorage.GetPropertiesAsync(attachment.BlobName, cancellationToken);
                if (properties.SizeBytes <= 0 || properties.SizeBytes > options.Value.Screenshots.MaxImageSizeBytes)
                {
                    throw new FeedbackSubmissionException("feedback_image_too_large", "A screenshot exceeds the 5 MB limit.");
                }

                var download = await attachmentStorage.OpenReadAsync(attachment.BlobName, cancellationToken);
                await using var source = download.Content;
                await using var uploaded = new MemoryStream();
                await CopyBoundedImageAsync(source, uploaded, options.Value.Screenshots.MaxImageSizeBytes, cancellationToken);
                var uploadedBytes = uploaded.ToArray();
                var uploadedHash = Convert.ToHexString(SHA256.HashData(uploadedBytes)).ToLowerInvariant();
                if (!uploadedHash.Equals(attachment.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new FeedbackSubmissionException("invalid_feedback_image", "A screenshot did not match the file selected by the client.");
                }
                await using var input = new MemoryStream(uploadedBytes, writable: false);
                var processed = await imageProcessor.ProcessAsync(
                    input,
                    options.Value.Screenshots.MaxImageSizeBytes,
                    cancellationToken);
                if (!processed.ContentType.Equals(attachment.ContentType, StringComparison.OrdinalIgnoreCase))
                {
                    throw new FeedbackSubmissionException("invalid_feedback_image", "A screenshot's bytes did not match its declared image type.");
                }
                await EnsureClaimOwnedAsync(feedbackId, token, cancellationToken);
                await using var sanitized = new MemoryStream(processed.Content, writable: false);
                await attachmentStorage.WriteAsync(attachment.StagedBlobName, sanitized, processed.ContentType, cancellationToken);
                processedAttachments.Add(new ProcessedAttachment(
                    attachment.Id,
                    attachment.StagedBlobName,
                    processed.ContentType,
                    processed.Content.LongLength,
                    processed.Width,
                    processed.Height,
                    processed.Sha256));
            }

            return await PromoteFinalizationAsync(feedbackId, userProfileId, token, processedAttachments, now, cancellationToken);
        }
        catch (FeedbackSubmissionException ex) when (IsTerminalImageFailure(ex.Code))
        {
            await FailFinalizationAsync(feedbackId, token, now, cancellationToken);
            throw;
        }
        catch (Exception ex) when (ex is AttachmentStorageNotFoundException or InvalidDataException)
        {
            await FailFinalizationAsync(feedbackId, token, now, cancellationToken);
            throw new FeedbackSubmissionException("invalid_feedback_image", "A selected screenshot is missing, corrupt, or unsupported.");
        }
        catch (FeedbackSubmissionException)
        {
            await ReleaseFinalizationAsync(feedbackId, token, now, CancellationToken.None);
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await ReleaseFinalizationAsync(feedbackId, token, now, CancellationToken.None);
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Feedback screenshot finalization failed. FeedbackId={FeedbackId}; ErrorType={ErrorType}", feedbackId, ex.GetType().Name);
            await ReleaseFinalizationAsync(feedbackId, token, now, CancellationToken.None);
            throw new FeedbackSubmissionException("feedback_images_unavailable", "Screenshots could not be verified right now. Please retry.");
        }
    }

    public async Task CancelAsync(long feedbackId, CancellationToken cancellationToken)
    {
        var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
        var now = timeProvider.GetUtcNow();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(5);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var changed = await db.UserFeedback
            .Where(item => item.Id == feedbackId && item.UserProfileId == userProfileId &&
                item.SubmissionState != Completed && item.SubmissionState != Canceled && item.SubmissionState != Finalizing)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.SubmissionState, Canceled), cancellationToken);
        if (changed != 1)
        {
            var state = await db.UserFeedback.Where(item => item.Id == feedbackId && item.UserProfileId == userProfileId)
                .Select(item => item.SubmissionState).SingleOrDefaultAsync(cancellationToken);
            if (state == Finalizing)
            {
                throw new FeedbackSubmissionException("feedback_submission_in_progress",
                    "This feedback submission is currently being finalized and cannot be canceled yet.");
            }
            return;
        }
        var feedback = await db.UserFeedback.Include(item => item.Attachments).SingleAsync(item => item.Id == feedbackId, cancellationToken);
        feedback.SubmissionState = Canceled;
        feedback.UpdatedAt = now;
        foreach (var attachment in feedback.Attachments)
        {
            attachment.UploadState = Canceled;
            attachment.UpdatedAt = now;
            await deletionQueue.EnqueueAsync(db, attachment.BlobName, null, "feedback_submission_canceled", cancellationToken);
            if (attachment.StagedBlobName.Length > 0)
            {
                await deletionQueue.EnqueueAsync(db, attachment.StagedBlobName, null, "feedback_submission_canceled_staged", cancellationToken);
                attachment.StagedBlobName = string.Empty;
            }
        }
        feedback.FinalizationToken = null;
        feedback.FinalizationStartedAt = null;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<FeedbackScreenshotDownloadLinkDto> CreateAdminDownloadLinkAsync(
        long feedbackId,
        long attachmentId,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var attachment = await db.UserFeedbackAttachments.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == attachmentId && item.FeedbackId == feedbackId, cancellationToken)
            ?? throw new KeyNotFoundException("Feedback screenshot not found.");
        var now = timeProvider.GetUtcNow();
        if (attachment.UploadState != Ready || attachment.ExpiredAt != null || attachment.RetentionExpiresAt <= now)
        {
            throw new FeedbackSubmissionException("feedback_image_expired", "This feedback screenshot is no longer available.");
        }

        var expiresAt = now.AddMinutes(15);
        var link = await attachmentStorage.CreateDownloadLinkAsync(attachment.BlobName, expiresAt, cancellationToken);
        return new FeedbackScreenshotDownloadLinkDto
        {
            DownloadUrl = link.Uri.ToString(),
            ExpiresAt = link.ExpiresAt,
            FileName = attachment.FileName,
            ContentType = attachment.ContentType,
            SizeBytes = attachment.SizeBytes
        };
    }

    public async Task<int> CleanupAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var take = Math.Clamp(options.Value.Screenshots.CleanupBatchSize, 1, 500);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(5);
        var staleIds = await FeedbackFinalizationOwnership.Stale(db).AsNoTracking()
            .OrderBy(item => item.Id).Select(item => item.Id).Take(take).ToListAsync(cancellationToken);
        var recovered = 0;
        foreach (var id in staleIds)
        {
            await using var recovery = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            recovery.Database.SetCommandTimeout(5);
            await using var transaction = await recovery.Database.BeginTransactionAsync(cancellationToken);
            if (await FeedbackFinalizationOwnership.RecoverStaleAsync(recovery, id, cancellationToken) != 1) continue;
            var staged = await recovery.UserFeedbackAttachments
                .Where(item => item.FeedbackId == id && item.StagedBlobName != "").ToListAsync(cancellationToken);
            foreach (var attachment in staged)
            {
                await deletionQueue.EnqueueAsync(recovery, attachment.StagedBlobName, null, "feedback_stale_finalization", cancellationToken);
                attachment.StagedBlobName = string.Empty;
                attachment.UpdatedAt = now;
            }
            await recovery.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            recovered++;
        }
        var candidates = await FeedbackAttachmentQueries.Expired(db, now).AsNoTracking()
            .Where(item => item.Feedback.SubmissionState != Finalizing).OrderBy(item => item.Id)
            .Select(item => new { item.Id, item.FeedbackId }).Take(take).ToListAsync(cancellationToken);
        var expired = 0;
        foreach (var candidate in candidates)
        {
            await using var cleanup = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            cleanup.Database.SetCommandTimeout(5);
            await using var transaction = await cleanup.Database.BeginTransactionAsync(cancellationToken);
            // Claim, promotion and cleanup serialize on the feedback row; do not erase an active attempt's blobs.
            var locked = await cleanup.UserFeedback.Where(item => item.Id == candidate.FeedbackId && item.SubmissionState != Finalizing)
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.UpdatedAt, now), cancellationToken);
            if (locked != 1) continue;
            var attachment = await FeedbackAttachmentQueries.Expired(cleanup, now).Include(item => item.Feedback)
                .SingleOrDefaultAsync(item => item.Id == candidate.Id, cancellationToken);
            if (attachment is null) continue;
            attachment.UploadState = Expired;
            attachment.ExpiredAt = now;
            attachment.UpdatedAt = now;
            if (attachment.Feedback.SubmissionState == Pending)
            {
                attachment.Feedback.SubmissionState = Canceled;
                attachment.Feedback.UpdatedAt = now;
            }
            await deletionQueue.EnqueueAsync(cleanup, attachment.BlobName, null, "feedback_screenshot_expired", cancellationToken);
            if (attachment.StagedBlobName.Length > 0)
            {
                await deletionQueue.EnqueueAsync(cleanup, attachment.StagedBlobName, null, "feedback_screenshot_expired_staged", cancellationToken);
                attachment.StagedBlobName = string.Empty;
            }
            await cleanup.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            expired++;
        }
        return expired + recovered;
    }

    public async Task<int> RecoverMissingSupportEmailsAsync(CancellationToken cancellationToken)
    {
        const int batchSize = 100;
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var feedbackRows = await db.UserFeedback.Include(item => item.Attachments)
            .Where(item => item.SubmissionState == Completed &&
                !db.TransactionalEmailOutboxMessages.Any(message =>
                    message.Template == FeedbackSupportEmailRequestFactory.TemplateCode &&
                    message.CorrelationId == "user_feedback_submitted:" + item.Id))
            .OrderBy(item => item.Id)
            .Take(batchSize)
            .ToListAsync(cancellationToken);
        if (feedbackRows.Count == 0) return 0;

        var added = 0;
        foreach (var feedback in feedbackRows)
        {
            if (await emailOutbox.AddOnceAsync(
                    db,
                    FeedbackSupportEmailRequestFactory.Create(feedback, options.Value.SupportEmail),
                    cancellationToken))
            {
                added++;
            }
        }
        if (added > 0) await db.SaveChangesAsync(cancellationToken);
        return added;
    }

    private async Task<FeedbackSubmissionDto> BuildSubmissionAsync(
        UserFeedbackEntity feedback,
        KanbanDbContext db,
        CancellationToken cancellationToken)
    {
        if (feedback.SubmissionState == Completed)
        {
            await emailOutbox.AddOnceAsync(
                db,
                FeedbackSupportEmailRequestFactory.Create(feedback, options.Value.SupportEmail),
                cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            return ToSubmissionDto(feedback, []);
        }

        if (feedback.SubmissionState == Finalizing)
        {
            throw new FeedbackSubmissionException("feedback_submission_in_progress", "This feedback submission is already being finalized.");
        }

        if (feedback.SubmissionState != Pending)
        {
            throw new FeedbackSubmissionException("feedback_submission_closed", "This feedback submission is no longer available.");
        }

        var now = timeProvider.GetUtcNow();
        var expiresAt = now.AddMinutes(Math.Clamp(options.Value.Screenshots.UploadSasMinutes, 1, 60));
        var uploads = new List<FeedbackScreenshotUploadSessionDto>();
        foreach (var attachment in feedback.Attachments.Where(item => item.UploadState == Pending).OrderBy(item => item.DisplayOrder))
        {
            attachment.UploadExpiresAt = expiresAt;
            var link = await attachmentStorage.CreateSizedUploadLinkAsync(attachment.BlobName, attachment.SizeBytes, attachment.ContentType, expiresAt, cancellationToken);
            uploads.Add(new FeedbackScreenshotUploadSessionDto
            {
                AttachmentId = attachment.Id,
                ClientAttachmentId = attachment.ClientAttachmentId,
                DisplayOrder = attachment.DisplayOrder,
                FileName = attachment.FileName,
                UploadUrl = link.Uri.ToString(),
                ExpiresAt = link.ExpiresAt,
                RequiredHeaders = new Dictionary<string, string>(link.RequiredHeaders, StringComparer.OrdinalIgnoreCase)
            });
        }
        await db.SaveChangesAsync(cancellationToken);
        return ToSubmissionDto(feedback, uploads);
    }

    private async Task<bool> AreScreenshotsAvailableAsync(CancellationToken cancellationToken)
    {
        var config = await GetConfigAsync(cancellationToken);
        return config.Available;
    }

    private IReadOnlyList<NormalizedDescriptor> NormalizeDescriptors(IReadOnlyList<FeedbackScreenshotDescriptorDto>? requested)
    {
        var values = requested ?? [];
        var configured = options.Value.Screenshots;
        var maxImages = Math.Clamp(configured.MaxImages, 0, 3);
        if (values.Count > maxImages)
        {
            throw new FeedbackSubmissionException("too_many_feedback_images", $"Feedback can include up to {maxImages} screenshots.");
        }

        var normalized = values.Select((item, index) => new NormalizedDescriptor(
            item.ClientAttachmentId,
            item.DisplayOrder <= 0 ? index + 1 : item.DisplayOrder,
            NormalizeFileName(item.FileName),
            NormalizeContentType(item.ContentType),
            item.SizeBytes,
            NormalizeSha256(item.Sha256))).OrderBy(item => item.DisplayOrder).ToList();

        if (normalized.Any(item => item.ClientAttachmentId == Guid.Empty) ||
            normalized.Select(item => item.ClientAttachmentId).Distinct().Count() != normalized.Count ||
            normalized.Select(item => item.DisplayOrder).Distinct().Count() != normalized.Count)
        {
            throw new FeedbackSubmissionException("invalid_feedback_descriptor", "Each screenshot must have a unique identity and display order.");
        }
        if (normalized.Any(item => item.SizeBytes <= 0 || item.SizeBytes > configured.MaxImageSizeBytes))
        {
            throw new FeedbackSubmissionException("feedback_image_too_large", "Each screenshot must be 5 MB or smaller.");
        }
        if (normalized.Sum(item => item.SizeBytes) > configured.MaxTotalSizeBytes)
        {
            throw new FeedbackSubmissionException("feedback_images_too_large", "Selected screenshots exceed the 15 MB total limit.");
        }
        if (normalized.Select(item => item.Sha256).Distinct(StringComparer.OrdinalIgnoreCase).Count() != normalized.Count)
        {
            throw new FeedbackSubmissionException("invalid_feedback_descriptor", "The same screenshot was selected more than once.");
        }
        return normalized;
    }

    private static NormalizedFeedback NormalizeRequest(SubmitUserFeedbackRequestDto request)
    {
        var category = NormalizeOptional(request.Category, 40).ToLowerInvariant();
        if (category is not ("bug" or "feature_request" or "billing_account" or "question_help" or "other"))
        {
            throw new ArgumentException("Invalid feedback category.");
        }
        var message = request.Message?.Trim() ?? string.Empty;
        if (message.Length == 0 || message.Length > 8000)
        {
            throw new ArgumentException("Feedback message is required and cannot exceed 8000 characters.");
        }
        return new NormalizedFeedback(category, message, request.CanContact, request.WorkspaceId,
            NormalizeOptional(request.ClientKind, 40), NormalizeOptional(request.AppVersion, 80),
            NormalizeOptional(request.PageOrView, 220), NormalizeOptional(request.OsOrBrowser, 500));
    }

    private async Task EnsureWorkspaceAccessAsync(KanbanDbContext db, int userProfileId, int? workspaceId, CancellationToken cancellationToken)
    {
        if (workspaceId == null) return;
        var allowed = await db.WorkspaceMembers.AsNoTracking()
            .AnyAsync(item => item.WorkspaceId == workspaceId && item.UserProfileId == userProfileId, cancellationToken);
        if (!allowed) throw new ArgumentException("Feedback workspace was not found.");
    }

    private static void EnsureSameSubmission(UserFeedbackEntity existing, string submissionHash)
    {
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(existing.SubmissionHash), Encoding.UTF8.GetBytes(submissionHash)))
        {
            throw new FeedbackSubmissionException("feedback_submission_conflict", "This feedback submission ID was already used for different feedback.");
        }
    }

    private async Task EnforceRateLimitAsync(KanbanDbContext db, int userProfileId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var count = await FeedbackSubmissionQueries.CountSinceAsync(db, userProfileId, now.AddHours(-1), cancellationToken);
        if (count >= Math.Max(1, options.Value.MaxSubmissionsPerHour))
        {
            throw new FeedbackThrottledException("You have sent several feedback messages recently. Please try again later.");
        }
    }

    private async Task<string> ResolvePlanCodeAsync(int userProfileId, CancellationToken cancellationToken)
    {
        try { return NormalizeOptional((await billingGateway.GetStatusAsync(userProfileId.ToString(), cancellationToken)).PlanCode, 80); }
        catch { return string.Empty; }
    }

    private async Task<UserFeedbackEntity> ClaimFinalizationAsync(
        long feedbackId, int userProfileId, Guid token, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(5);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await FeedbackFinalizationOwnership.ClaimAsync(db, feedbackId, userProfileId, token, cancellationToken) != 1)
        {
            var state = await db.UserFeedback.AsNoTracking()
                .Where(item => item.Id == feedbackId && item.UserProfileId == userProfileId)
                .Select(item => item.SubmissionState).SingleOrDefaultAsync(cancellationToken);
            if (state is null) throw new KeyNotFoundException("Feedback not found.");
            throw state == Finalizing
                ? new FeedbackSubmissionException("feedback_submission_in_progress", "This feedback submission is already being finalized.")
                : new FeedbackSubmissionException("feedback_submission_closed", "This feedback submission can no longer be completed.");
        }

        var feedback = await db.UserFeedback.Include(item => item.Attachments).SingleAsync(item => item.Id == feedbackId, cancellationToken);
        now = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, cancellationToken));
        foreach (var attachment in feedback.Attachments.Where(item => item.UploadState != Ready))
        {
            if (attachment.StagedBlobName.Length > 0)
            {
                await deletionQueue.EnqueueAsync(db, attachment.StagedBlobName, null, "feedback_stale_finalization", cancellationToken);
            }

            attachment.StagedBlobName = $"feedback/{userProfileId}/{feedbackId}/staged/{Guid.NewGuid():N}";
            attachment.UpdatedAt = now;
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return feedback;
    }

    private async Task EnsureClaimOwnedAsync(long feedbackId, Guid token, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(5);
        var owned = await FeedbackFinalizationOwnership.Owned(db, feedbackId, token).AsNoTracking().AnyAsync(cancellationToken);
        if (!owned)
        {
            throw new FeedbackSubmissionException("feedback_submission_in_progress", "This feedback finalization claim is no longer active.");
        }
    }

    private async Task<UserFeedbackDto> PromoteFinalizationAsync(
        long feedbackId,
        int userProfileId,
        Guid token,
        IReadOnlyList<ProcessedAttachment> processed,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(5);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await FeedbackFinalizationOwnership.LockOwnedAsync(db, feedbackId, token, cancellationToken) != 1)
        {
            throw new FeedbackSubmissionException("feedback_submission_in_progress", "This feedback finalization claim is no longer active.");
        }
        var feedback = await db.UserFeedback.Include(item => item.Attachments)
            .SingleAsync(item => item.Id == feedbackId && item.UserProfileId == userProfileId, cancellationToken);
        if (feedback.SubmissionState != Finalizing || feedback.FinalizationToken != token)
        {
            throw new FeedbackSubmissionException("feedback_submission_in_progress", "This feedback finalization claim is no longer active.");
        }

        var byId = processed.ToDictionary(item => item.AttachmentId);
        foreach (var attachment in feedback.Attachments.Where(item => item.UploadState != Ready))
        {
            if (!byId.TryGetValue(attachment.Id, out var result) ||
                !string.Equals(attachment.StagedBlobName, result.StagedBlobName, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("A finalized screenshot did not match its durable staging record.");
            }

            await deletionQueue.EnqueueAsync(db, attachment.BlobName, null, "feedback_raw_promoted", cancellationToken);
            attachment.BlobName = result.StagedBlobName;
            attachment.StagedBlobName = string.Empty;
            attachment.ContentType = result.ContentType;
            attachment.SizeBytes = result.SizeBytes;
            attachment.Width = result.Width;
            attachment.Height = result.Height;
            attachment.Sha256 = result.Sha256;
            attachment.UploadState = Ready;
            attachment.CompletedAt = now;
            attachment.UpdatedAt = now;
        }

        if (feedback.Attachments.Select(item => item.Sha256).Distinct(StringComparer.OrdinalIgnoreCase).Count() != feedback.Attachments.Count)
        {
            throw new FeedbackSubmissionException("duplicate_feedback_image", "The same screenshot was selected more than once.");
        }

        await emailOutbox.AddOnceAsync(
            db,
            FeedbackSupportEmailRequestFactory.Create(feedback, options.Value.SupportEmail),
            cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (await FeedbackFinalizationOwnership.FinishAsync(db, feedbackId, token, Completed, cancellationToken) != 1)
        {
            throw new FeedbackSubmissionException("feedback_submission_in_progress", "This feedback finalization claim is no longer active.");
        }
        await transaction.CommitAsync(cancellationToken);
        feedback.SubmissionState = Completed;
        feedback.FinalizationToken = null;
        feedback.FinalizationStartedAt = null;
        feedback.CompletedAt = now;
        feedback.UpdatedAt = now;
        return ToFeedbackDto(feedback);
    }

    private async Task ReleaseFinalizationAsync(long feedbackId, Guid token, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(5);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await FeedbackFinalizationOwnership.LockOwnedAsync(db, feedbackId, token, cancellationToken) != 1) return;
        var feedback = await db.UserFeedback.Include(item => item.Attachments)
            .SingleOrDefaultAsync(item => item.Id == feedbackId && item.FinalizationToken == token, cancellationToken);
        if (feedback == null) return;
        foreach (var attachment in feedback.Attachments.Where(item => item.StagedBlobName.Length > 0))
        {
            await deletionQueue.EnqueueAsync(db, attachment.StagedBlobName, null, "feedback_finalization_released", cancellationToken);
            attachment.StagedBlobName = string.Empty;
            attachment.UpdatedAt = now;
        }
        await db.SaveChangesAsync(cancellationToken);
        if (await FeedbackFinalizationOwnership.FinishAsync(db, feedbackId, token, Pending, cancellationToken) != 1) return;
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task FailFinalizationAsync(long feedbackId, Guid token, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(5);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await FeedbackFinalizationOwnership.LockOwnedAsync(db, feedbackId, token, cancellationToken) != 1) return;
        var feedback = await db.UserFeedback.Include(item => item.Attachments)
            .SingleOrDefaultAsync(item => item.Id == feedbackId && item.FinalizationToken == token, cancellationToken);
        if (feedback == null) return;
        foreach (var attachment in feedback.Attachments)
        {
            await deletionQueue.EnqueueAsync(db, attachment.BlobName, null, "feedback_image_invalid", cancellationToken);
            if (attachment.StagedBlobName.Length > 0)
            {
                await deletionQueue.EnqueueAsync(db, attachment.StagedBlobName, null, "feedback_image_invalid_staged", cancellationToken);
                attachment.StagedBlobName = string.Empty;
            }
            attachment.UploadState = Failed;
            attachment.UpdatedAt = now;
        }
        await db.SaveChangesAsync(cancellationToken);
        if (await FeedbackFinalizationOwnership.FinishAsync(db, feedbackId, token, Failed, cancellationToken) != 1) return;
        await transaction.CommitAsync(cancellationToken);
    }

    private static bool IsTerminalImageFailure(string code) =>
        code is "invalid_feedback_image" or "feedback_image_too_large" or "duplicate_feedback_image";

    private sealed record ProcessedAttachment(
        long AttachmentId,
        string StagedBlobName,
        string ContentType,
        long SizeBytes,
        int Width,
        int Height,
        string Sha256);

    private static string ComputeSubmissionHash(NormalizedFeedback feedback, IReadOnlyList<NormalizedDescriptor> descriptors)
    {
        var json = JsonSerializer.Serialize(new { feedback, descriptors });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }

    private static string BuildMetadataJson(UserProfileEntity profile, NormalizedFeedback feedback)
    {
        if (feedback.Category != "billing_account" || string.IsNullOrWhiteSpace(profile.BillingEmail)) return "{}";
        return JsonSerializer.Serialize(new Dictionary<string, string> { ["billingEmail"] = NormalizeOptional(profile.BillingEmail, 320) });
    }

    private static string NormalizeFileName(string? value)
    {
        var name = Path.GetFileName(value?.Trim() ?? string.Empty);
        if (name.Length == 0) name = "screenshot";
        name = string.Concat(name.Where(ch => !char.IsControl(ch)));
        return name.Length > 180 ? name[..180] : name;
    }

    private static string NormalizeContentType(string? value)
    {
        var type = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!AcceptedContentTypes.Contains(type, StringComparer.Ordinal))
            throw new FeedbackSubmissionException("invalid_feedback_descriptor", "Only PNG, JPG, and WebP screenshots are supported.");
        return type;
    }

    private static string NormalizeSha256(string? value)
    {
        var hash = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (hash.Length != 64 || hash.Any(ch => !Uri.IsHexDigit(ch)))
            throw new FeedbackSubmissionException("invalid_feedback_descriptor", "A valid screenshot hash is required.");
        return hash;
    }

    private static string NormalizeOptional(string? value, int maxLength)
    {
        var normalized = value?.Trim() ?? string.Empty;
        return normalized.Length > maxLength ? normalized[..maxLength] : normalized;
    }

    private static FeedbackSubmissionDto ToSubmissionDto(UserFeedbackEntity entity, IReadOnlyList<FeedbackScreenshotUploadSessionDto> uploads) => new()
    {
        FeedbackId = entity.Id,
        ClientSubmissionId = entity.ClientSubmissionId ?? Guid.Empty,
        SubmissionState = entity.SubmissionState,
        Uploads = uploads
    };

    internal static UserFeedbackDto ToFeedbackDto(UserFeedbackEntity entity) => new()
    {
        Id = entity.Id, UserProfileId = entity.UserProfileId, WorkspaceId = entity.WorkspaceId,
        Category = entity.Category, Message = entity.Message, CanContact = entity.CanContact,
        ContactEmail = entity.ContactEmail, DisplayName = entity.DisplayName, ClientKind = entity.ClientKind,
        AppVersion = entity.AppVersion, PageOrView = entity.PageOrView, OsOrBrowser = entity.OsOrBrowser,
        PlanCode = entity.PlanCode, Status = entity.Status, SubmissionState = entity.SubmissionState,
        MetadataJson = entity.MetadataJson, CreatedAt = entity.CreatedAt, UpdatedAt = entity.UpdatedAt,
        Attachments = entity.Attachments.OrderBy(item => item.DisplayOrder).Select(item => new UserFeedbackAttachmentDto
        {
            Id = item.Id, ClientAttachmentId = item.ClientAttachmentId, DisplayOrder = item.DisplayOrder,
            FileName = item.FileName, ContentType = item.ContentType, SizeBytes = item.SizeBytes,
            Width = item.Width, Height = item.Height, UploadState = item.UploadState,
            RetentionExpiresAt = item.RetentionExpiresAt, ExpiredAt = item.ExpiredAt
        }).ToList()
    };

    private sealed record NormalizedFeedback(string Category, string Message, bool CanContact, int? WorkspaceId,
        string ClientKind, string AppVersion, string PageOrView, string OsOrBrowser);
    private sealed record NormalizedDescriptor(Guid ClientAttachmentId, int DisplayOrder, string FileName,
        string ContentType, long SizeBytes, string Sha256);
}
