using KanbanTasker.Application.Email;
using KanbanTasker.DataAccess.Entities;

namespace KanbanTasker.Application.Feedback;

internal static class FeedbackSupportEmailRequestFactory
{
    public const string TemplateCode = "user_feedback_submitted";

    public static string GetCorrelationId(long feedbackId) => $"user_feedback_submitted:{feedbackId}";

    public static TransactionalEmailRequest Create(UserFeedbackEntity feedback, string? supportEmail) =>
        new(
            TransactionalEmailTemplate.UserFeedbackSubmitted,
            string.IsNullOrWhiteSpace(supportEmail) ? "support@example.invalid" : supportEmail.Trim(),
            "Kanban Tasker Support",
            feedback.UserProfileId,
            GetCorrelationId(feedback.Id),
            new Dictionary<string, string?>
            {
                ["feedbackId"] = feedback.Id.ToString(),
                ["category"] = feedback.Category,
                ["status"] = feedback.Status,
                ["submittedAt"] = feedback.CreatedAt.ToString("O"),
                ["canContact"] = feedback.CanContact ? "yes" : "no",
                ["contactEmail"] = feedback.ContactEmail,
                ["displayName"] = feedback.DisplayName,
                ["clientKind"] = feedback.ClientKind,
                ["appVersion"] = feedback.AppVersion,
                ["pageOrView"] = feedback.PageOrView,
                ["planCode"] = feedback.PlanCode,
                ["attachmentCount"] = feedback.Attachments.Count.ToString(),
                ["message"] = feedback.Message
            });
}
