using KanbanTasker.DataAccess.Repositories.Contracts;
using System.Text.Json;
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

public sealed class UserFeedbackService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IWorkspaceProvisioningService workspaceProvisioningService,
    IBillingGateway billingGateway,
    ITransactionalEmailOutbox emailOutbox,
    TimeProvider timeProvider,
    IOptions<FeedbackOptions> options,
    ILogger<UserFeedbackService> logger,
    IFeedbackSubmissionWorkflow? submissionWorkflow = null,
    KanbanTasker.Application.Admin.AdminFeedbackTriageService? triage = null) : IUserFeedbackService
{
    private const string CategoryBug = "bug";
    private const string CategoryFeatureRequest = "feature_request";
    private const string CategoryBillingAccount = "billing_account";
    private const string CategoryQuestionHelp = "question_help";
    private const string CategoryOther = "other";
    private const string StatusNew = "new";
    private const string StatusReviewed = "reviewed";
    private const string StatusClosed = "closed";

    private static readonly string[] AllowedCategories =
    [
        CategoryBug,
        CategoryFeatureRequest,
        CategoryBillingAccount,
        CategoryQuestionHelp,
        CategoryOther
    ];

    private static readonly string[] AllowedStatuses =
    [
        StatusNew,
        StatusReviewed,
        StatusClosed
    ];

    public Task<FeedbackScreenshotConfigDto> GetConfigAsync(CancellationToken cancellationToken = default) =>
        RequireSubmissionWorkflow().GetConfigAsync(cancellationToken);

    public Task<FeedbackSubmissionDto> CreateSubmissionAsync(
        CreateFeedbackSubmissionRequestDto request,
        CancellationToken cancellationToken = default) =>
        RequireSubmissionWorkflow().CreateAsync(request, cancellationToken);

    public Task<UserFeedbackDto> CompleteSubmissionAsync(long feedbackId, CancellationToken cancellationToken = default) =>
        RequireSubmissionWorkflow().CompleteAsync(feedbackId, cancellationToken);

    public Task CancelSubmissionAsync(long feedbackId, CancellationToken cancellationToken = default) =>
        RequireSubmissionWorkflow().CancelAsync(feedbackId, cancellationToken);

    public Task<FeedbackScreenshotDownloadLinkDto> CreateAdminAttachmentDownloadLinkAsync(
        long feedbackId,
        long attachmentId,
        CancellationToken cancellationToken = default) =>
        RequireSubmissionWorkflow().CreateAdminDownloadLinkAsync(feedbackId, attachmentId, cancellationToken);

    public Task<int> CleanupScreenshotsAsync(CancellationToken cancellationToken = default) =>
        RequireSubmissionWorkflow().CleanupAsync(cancellationToken);

    public Task<int> RecoverMissingSupportEmailsAsync(CancellationToken cancellationToken = default) =>
        RequireSubmissionWorkflow().RecoverMissingSupportEmailsAsync(cancellationToken);

    private IFeedbackSubmissionWorkflow RequireSubmissionWorkflow() =>
        submissionWorkflow ?? throw new InvalidOperationException("Feedback screenshot workflow is not configured.");

    public async Task<UserFeedbackDto> SubmitAsync(
        SubmitUserFeedbackRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
        var now = timeProvider.GetUtcNow();
        var normalized = NormalizeSubmitRequest(request);
        var maxPerHour = Math.Max(1, options.Value.MaxSubmissionsPerHour);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await EnsureWorkspaceAccessAsync(db, userProfileId, normalized.WorkspaceId, cancellationToken);
        var profile = await db.UserProfiles
            .AsNoTracking()
            .SingleOrDefaultAsync(user => user.Id == userProfileId, cancellationToken);
        if (profile == null)
        {
            throw new KeyNotFoundException("User profile not found.");
        }

        var planCode = await ResolvePlanCodeAsync(userProfileId, cancellationToken);
        var metadataJson = BuildMetadataJson(profile, normalized);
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
            PlanCode = planCode,
            Status = StatusNew,
            ClientSubmissionId = Guid.NewGuid(),
            SubmissionState = "completed",
            MetadataJson = metadataJson,
            CreatedAt = now,
            UpdatedAt = now,
            CompletedAt = now
        };

        await using var transaction = await ProfileMutationLock.BeginAsync(db, userProfileId, cancellationToken);
        await Account.AccountDeletionMutationAdmission.RequireActiveActorAsync(db, userProfileId, cancellationToken);
        now = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, cancellationToken));
        await EnsureWorkspaceAccessAsync(db, userProfileId, normalized.WorkspaceId, cancellationToken);
        if (await FeedbackSubmissionQueries.CountSinceAsync(db, userProfileId, now.AddHours(-1), cancellationToken) >= maxPerHour)
        {
            throw new FeedbackThrottledException("You have sent several feedback messages recently. Please try again later.");
        }

        entity.CreatedAt = now;
        entity.UpdatedAt = now;
        entity.CompletedAt = now;
        db.UserFeedback.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        await emailOutbox.AddOnceAsync(
            db,
            FeedbackSupportEmailRequestFactory.Create(entity, options.Value.SupportEmail),
            cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ToDto(entity);
    }

    public async Task<IReadOnlyList<UserFeedbackDto>> GetAdminListAsync(
        string? status = null,
        string? category = null,
        int? limit = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedStatus = string.IsNullOrWhiteSpace(status) ? null : NormalizeStatus(status);
        var normalizedCategory = string.IsNullOrWhiteSpace(category) ? null : NormalizeCategory(category);
        var take = Math.Clamp(limit ?? 50, 1, 200);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var query = db.UserFeedback.AsNoTracking();
        if (normalizedStatus != null)
        {
            query = query.Where(feedback => feedback.Status == normalizedStatus);
        }

        if (normalizedCategory != null)
        {
            query = query.Where(feedback => feedback.Category == normalizedCategory);
        }

        var rows = await LoadAdminRowsAsync(db, query, take, cancellationToken);

        return rows.Select(ToDto).ToList();
    }

    public async Task<UserFeedbackDto> GetAdminDetailAsync(
        long feedbackId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var row = await db.UserFeedback
            .AsNoTracking()
            .Include(feedback => feedback.Attachments)
            .SingleOrDefaultAsync(feedback => feedback.Id == feedbackId, cancellationToken);
        if (row == null)
        {
            throw new KeyNotFoundException("Feedback not found.");
        }

        return ToDto(row);
    }

    public async Task<UserFeedbackDto> UpdateStatusAsync(
        long feedbackId,
        UpdateUserFeedbackStatusRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var workflow = triage ?? throw new InvalidOperationException("Admin triage is not configured.");
        await workflow.UpdateStatusAsync(feedbackId, NormalizeStatus(request.Status), cancellationToken);
        return await GetAdminDetailAsync(feedbackId, cancellationToken);
    }

    private async Task EnsureWorkspaceAccessAsync(
        KanbanDbContext db,
        int userProfileId,
        int? workspaceId,
        CancellationToken cancellationToken)
    {
        if (workspaceId == null)
        {
            return;
        }

        var hasAccess = await db.WorkspaceMembers
            .AsNoTracking()
            .AnyAsync(
                member => member.WorkspaceId == workspaceId.Value &&
                          member.UserProfileId == userProfileId,
                cancellationToken);
        if (!hasAccess)
        {
            throw new ArgumentException("Feedback workspace was not found.");
        }
    }

    private static async Task<List<UserFeedbackEntity>> LoadAdminRowsAsync(
        KanbanDbContext db,
        IQueryable<UserFeedbackEntity> query,
        int take,
        CancellationToken cancellationToken)
    {
        if (!IsSqliteProvider(db))
        {
            return await query
                .OrderByDescending(feedback => feedback.CreatedAt)
                .ThenByDescending(feedback => feedback.Id)
                .Take(take)
                .ToListAsync(cancellationToken);
        }

        var rows = await query.ToListAsync(cancellationToken);
        return rows
            .OrderByDescending(feedback => feedback.CreatedAt)
            .ThenByDescending(feedback => feedback.Id)
            .Take(take)
            .ToList();
    }

    private static bool IsSqliteProvider(KanbanDbContext db) =>
        db.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true;

    private async Task<string> ResolvePlanCodeAsync(int userProfileId, CancellationToken cancellationToken)
    {
        try
        {
            var status = await billingGateway.GetStatusAsync(userProfileId.ToString(), cancellationToken);
            return NormalizeOptional(status.PlanCode, 80);
        }
        catch (Exception ex)
        {
            logger.LogDebug(
                "Could not resolve Billing plan code for feedback. ErrorType={ErrorType}",
                ex.GetType().FullName);
            return string.Empty;
        }
    }

    private static string BuildMetadataJson(UserProfileEntity profile, NormalizedFeedback normalized)
    {
        var metadata = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["billingEmail"] = normalized.Category == CategoryBillingAccount
                ? NormalizeOptional(profile.BillingEmail, 320)
                : null
        };

        var json = JsonSerializer.Serialize(metadata.Where(pair => !string.IsNullOrWhiteSpace(pair.Value))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));
        return json.Length > 4000 ? "{}" : json;
    }

    private static NormalizedFeedback NormalizeSubmitRequest(SubmitUserFeedbackRequestDto request) =>
        new(
            NormalizeCategory(request.Category),
            NormalizeRequired(request.Message, "Feedback message", 8000),
            request.CanContact,
            request.WorkspaceId,
            NormalizeOptional(request.ClientKind, 40),
            NormalizeOptional(request.AppVersion, 80),
            NormalizeOptional(request.PageOrView, 220),
            NormalizeOptional(request.OsOrBrowser, 500));

    private static string NormalizeCategory(string value)
    {
        var normalized = NormalizeOptional(value, 40).ToLowerInvariant();
        if (!AllowedCategories.Contains(normalized, StringComparer.Ordinal))
        {
            throw new ArgumentException("Invalid feedback category.");
        }

        return normalized;
    }

    private static string NormalizeStatus(string value)
    {
        var normalized = NormalizeOptional(value, 40).ToLowerInvariant();
        if (!AllowedStatuses.Contains(normalized, StringComparer.Ordinal))
        {
            throw new ArgumentException("Invalid feedback status.");
        }

        return normalized;
    }

    private static string NormalizeRequired(string value, string name, int maxLength)
    {
        var normalized = value.Trim();
        if (normalized.Length == 0)
        {
            throw new ArgumentException($"{name} is required.");
        }

        if (normalized.Length > maxLength)
        {
            throw new ArgumentException($"{name} cannot exceed {maxLength} characters.");
        }

        return normalized;
    }

    private static string NormalizeOptional(string? value, int maxLength)
    {
        var normalized = value?.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return string.Empty;
        }

        return normalized.Length > maxLength ? normalized[..maxLength] : normalized;
    }

    private static UserFeedbackDto ToDto(UserFeedbackEntity entity) => new()
    {
        Id = entity.Id,
        UserProfileId = entity.UserProfileId,
        WorkspaceId = entity.WorkspaceId,
        Category = entity.Category,
        Message = entity.Message,
        CanContact = entity.CanContact,
        ContactEmail = entity.ContactEmail,
        DisplayName = entity.DisplayName,
        ClientKind = entity.ClientKind,
        AppVersion = entity.AppVersion,
        PageOrView = entity.PageOrView,
        OsOrBrowser = entity.OsOrBrowser,
        PlanCode = entity.PlanCode,
        Status = entity.Status,
        SubmissionState = entity.SubmissionState,
        MetadataJson = entity.MetadataJson,
        Attachments = entity.Attachments.OrderBy(item => item.DisplayOrder).Select(item => new UserFeedbackAttachmentDto
        {
            Id = item.Id,
            ClientAttachmentId = item.ClientAttachmentId,
            DisplayOrder = item.DisplayOrder,
            FileName = item.FileName,
            ContentType = item.ContentType,
            SizeBytes = item.SizeBytes,
            Width = item.Width,
            Height = item.Height,
            UploadState = item.UploadState,
            RetentionExpiresAt = item.RetentionExpiresAt,
            ExpiredAt = item.ExpiredAt
        }).ToList(),
        CreatedAt = entity.CreatedAt,
        UpdatedAt = entity.UpdatedAt
    };

    private sealed record NormalizedFeedback(
        string Category,
        string Message,
        bool CanContact,
        int? WorkspaceId,
        string ClientKind,
        string AppVersion,
        string PageOrView,
        string OsOrBrowser);
}
