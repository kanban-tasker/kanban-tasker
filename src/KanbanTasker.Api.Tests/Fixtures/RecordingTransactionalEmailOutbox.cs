using KanbanTasker.Application.Email;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Api.Tests;

internal sealed class RecordingTransactionalEmailOutbox : ITransactionalEmailOutbox
{
    private readonly object _lock = new();
    public List<TransactionalEmailRequest> Requests { get; } = [];

    public Task EnqueueAsync(
        TransactionalEmailRequest request,
        CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            Requests.Add(request);
        }

        return Task.CompletedTask;
    }

    public Task EnqueueOnceAsync(
        TransactionalEmailRequest request,
        CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            if (!Requests.Any(existing =>
                    existing.Template == request.Template &&
                    string.Equals(existing.CorrelationId, request.CorrelationId, StringComparison.Ordinal)))
            {
                Requests.Add(request);
            }
        }

        return Task.CompletedTask;
    }

    public async Task<bool> AddOnceAsync(
        KanbanDbContext db,
        TransactionalEmailRequest request,
        CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            if (!Requests.Any(existing =>
                    existing.Template == request.Template &&
                    string.Equals(existing.CorrelationId, request.CorrelationId, StringComparison.Ordinal)))
            {
                Requests.Add(request);
            }
        }

        var exists = db.TransactionalEmailOutboxMessages.Local.Any(message =>
                message.Template == "user_feedback_submitted" && message.CorrelationId == request.CorrelationId) ||
            await db.TransactionalEmailOutboxMessages.AsNoTracking().AnyAsync(message =>
                message.Template == "user_feedback_submitted" && message.CorrelationId == request.CorrelationId,
                cancellationToken);
        if (exists) return false;

        var now = DateTimeOffset.UtcNow;
        db.TransactionalEmailOutboxMessages.Add(new TransactionalEmailOutboxMessageEntity
        {
            Template = "user_feedback_submitted",
            Status = "queued",
            RecipientEmail = request.RecipientEmail ?? string.Empty,
            Subject = "Test feedback",
            BodyText = "Test feedback",
            BodyHtml = "Test feedback",
            UserProfileId = request.UserProfileId,
            CorrelationId = request.CorrelationId ?? string.Empty,
            NextAttemptAt = now.UtcDateTime,
            CreatedAt = now,
            UpdatedAt = now
        });
        return true;
    }
}
