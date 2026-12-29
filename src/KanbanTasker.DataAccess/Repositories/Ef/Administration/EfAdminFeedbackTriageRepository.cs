using System.Data;
using System.Globalization;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfAdminFeedbackTriageRepository(
    IDbContextFactory<KanbanDbContext> factory,
    IAdminAuditContext audit,
    TimeProvider clock) : IAdminFeedbackTriageRepository
{
    public async Task<AdminFeedbackTriageDto> GetAsync(long id, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await FindAsync(db, id, ct);
        return await MapAsync(db, row, ct);
    }

    public Task<AdminFeedbackTriageDto> UpdateAsync(long id, UpdateAdminFeedbackTriageDto request, CancellationToken ct) =>
        SaveAsync(id, request, null, ct);

    public async Task UpdateStatusAsync(long id, string status, CancellationToken ct) =>
        _ = await SaveAsync(id, null, status, ct);

    private async Task<AdminFeedbackTriageDto> SaveAsync(
        long id, UpdateAdminFeedbackTriageDto? request, string? statusOnly, CancellationToken ct)
    {
        var actor = audit.Current ?? throw new InvalidOperationException("Admin audit identity is required.");
        try
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            // Serializable predicate reads protect both ends of concurrent duplicate links.
            // Provider serialization/deadlock conflicts become 409; administrative writes are never retried.
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var row = await FindAsync(db, id, ct);
            if (request is not null && request.ExpectedRevision != row.TriageRevision)
                throw new AdminTriageConflictException();

            var status = request?.Status ?? statusOnly!;
            var duplicate = request is null ? row.DuplicateOfId : request.DuplicateOfId;
            await ValidateDuplicateAsync(db, row, duplicate, status, ct);
            if (duplicate is not null && duplicate != row.DuplicateOfId)
                status = "closed";

            row.Status = status;
            if (request is not null)
            {
                row.Priority = request.Priority;
                row.ResolutionNote = request.ResolutionNote;
                row.DuplicateOfId = duplicate;
                row.GithubIssueUrl = request.GithubIssueUrl;
            }
            row.TriageRevision++;
            row.UpdatedAt = clock.GetUtcNow();
            row.TriageUpdatedAt = row.UpdatedAt;
            row.TriageUpdatedBy = actor.ObjectId;
            db.AdminAuditEvents.Add(new AdminAuditEventEntity
            {
                TenantId = actor.TenantId,
                ActorObjectId = actor.ObjectId,
                Action = request is null ? "feedback.status" : "feedback.triage",
                TargetId = id,
                TargetType = "feedback",
                TargetKey = id.ToString(CultureInfo.InvariantCulture),
                Outcome = "succeeded",
                OccurredAt = clock.GetUtcNow(),
                CorrelationId = actor.CorrelationId
            });
            await db.SaveChangesAsync(ct);
            var result = await MapAsync(db, row, ct);
            await transaction.CommitAsync(ct);
            return result;
        }
        catch (Exception ex) when (IsConflict(ex))
        {
            throw new AdminTriageConflictException();
        }
    }

    private static async Task ValidateDuplicateAsync(
        KanbanDbContext db, UserFeedbackEntity row, long? targetId, string status, CancellationToken ct)
    {
        if (targetId is null)
            return;
        if (targetId == row.Id)
            throw new ArgumentException("A submission cannot duplicate itself.");
        if (targetId == row.DuplicateOfId)
        {
            if (status != "closed")
                throw new ArgumentException("Clear the duplicate link before reopening this submission.");
            return; // A retained link may refer to a subsequently deleted original.
        }
        if (await db.UserFeedback.AnyAsync(x => x.DuplicateOfId == row.Id, ct))
            throw new ArgumentException("An original with duplicates cannot itself become a duplicate.");
        var target = await db.UserFeedback.SingleOrDefaultAsync(x => x.Id == targetId, ct)
            ?? throw new ArgumentException("The original submission does not exist.");
        if (target.DuplicateOfId is not null)
            throw new ArgumentException("Choose an original submission, not another duplicate.");
    }

    private static async Task<UserFeedbackEntity> FindAsync(KanbanDbContext db, long id, CancellationToken ct) =>
        await db.UserFeedback.SingleOrDefaultAsync(x => x.Id == id, ct)
        ?? throw new KeyNotFoundException("Feedback not found.");

    private static async Task<AdminFeedbackTriageDto> MapAsync(KanbanDbContext db, UserFeedbackEntity row, CancellationToken ct) =>
        new(row.Id, row.Status, row.Priority, row.ResolutionNote, row.DuplicateOfId,
            row.DuplicateOfId is null || await db.UserFeedback.AnyAsync(x => x.Id == row.DuplicateOfId, ct),
            await db.UserFeedback.CountAsync(x => x.DuplicateOfId == row.Id, ct),
            row.GithubIssueUrl, row.TriageRevision, row.TriageUpdatedAt, row.TriageUpdatedBy);

    private static bool IsConflict(Exception ex) => ex switch
    {
        DbUpdateConcurrencyException => true,
        PostgresException { SqlState: "40001" or "40P01" } => true,
        SqlException { Number: 1205 or 3960 } => true,
        SqliteException { SqliteErrorCode: 5 or 6 } => true,
        // Npgsql's execution strategy can wrap a serialization failure in
        // InvalidOperationException as well as DbUpdateException. Only recognized
        // provider conflict codes are mapped; other wrapped failures still escape.
        { InnerException: { } inner } => IsConflict(inner),
        _ => false
    };
}
