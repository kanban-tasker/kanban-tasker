using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Mcp;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Application.Kanban;

public sealed partial class WorkspaceKanbanService
{
    public async Task<DelegatedTaskWriteResult> SaveAsync(DelegatedExecutionContext context, int workspaceId,
        DelegatedTaskCommand command, CancellationToken cancellationToken)
    {
        // Ordinary application construction has no module authority dependency. Only
        // qualified module composition supplies it; there is no first-party fallback.
        var authorization = delegatedAuthorization ?? throw new DelegatedAccessDeniedException();
        command = DelegatedTaskCommandValidation.Normalize(command);
        await authorization.AuthorizeAsync(context, command.Scope, workspaceId, cancellationToken);
        var session = await workspaceProvisioningService.GetWorkspaceAsync(workspaceId, cancellationToken);
        if (session.UserProfileId != context.UserProfileId || session.WorkspaceId != workspaceId)
        {
            throw new DelegatedAccessDeniedException();
        }

        var writeAdmission = delegatedWriteAdmission ?? throw new DelegatedAccessDeniedException();
        await using var capacity = await writeAdmission.EnterTransactionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        var module = new McpMutationTransaction(db);
        var identity = new McpOperationIdentity(context.UserProfileId, context.GrantId, workspaceId,
            command.Operation, command.OperationKey, SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(command, command.GetType())));
        var now = DateTimeOffset.UtcNow;
        var grant = await authorization.AuthorizeAsync(context, command.Scope, workspaceId, cancellationToken);
        var receipt = await module.ReadReceiptAsync(identity, now, cancellationToken);
        if (receipt.State != McpReceiptState.Missing)
        {
            return await RecoverAsync(module, workspaceId, receipt, cancellationToken);
        }

        var task = await PrepareTaskAsync(db, module, workspaceId, command, cancellationToken);
        await writeAdmission
            .AuthorizeAsync(context, command.Scope, workspaceId, cancellationToken);
        var outcome = command is MoveDelegatedTask move
            ? await PersistDelegatedMoveAsync(db, session, transaction, task, move, cancellationToken)
            : await PersistTaskAsync(db, session, transaction, task, cancellationToken);
        long version;
        try
        {
            version = await module.WriteReceiptAsync(identity, outcome.Task.Id, now, grant.AbsoluteExpiresAt, cancellationToken);
        }
        catch (Exception exception) when (McpStorageCapacityException.IsCapacityFailure(exception))
        {
            // This failure precedes CommitAsync; disposing the owned transaction rolls
            // back the task, reminders and reservation together. Post-commit failures
            // remain uncertain outcomes and must not use this capacity classification.
            throw new DelegatedCapacityException(unavailable: true);
        }

        await transaction.CommitAsync(cancellationToken);
        LogTaskSave(session, outcome);

        return new DelegatedTaskWriteResult(outcome.Task.Id, version.ToString(CultureInfo.InvariantCulture), false);
    }

    private static async Task<DelegatedTaskWriteResult> RecoverAsync(McpMutationTransaction module,
        int workspaceId, McpReceiptRead receipt, CancellationToken cancellationToken)
    {
        // Reauthorize the current object even for expired/conflicting receipts.
        // A used-key marker without recoverable object identity never authorizes replay.
        if (receipt.TaskId is not { } id ||
            await module.LockTaskAsync(workspaceId, id, cancellationToken) is null)
        {
            throw new DelegatedAccessDeniedException();
        }

        if (receipt.State == McpReceiptState.Conflict)
        {
            throw new DelegatedWriteConflictException();
        }

        if (receipt.State == McpReceiptState.Expired)
        {
            throw new DelegatedOperationExpiredException();
        }

        if (receipt.Version is not { } version)
        {
            throw new DelegatedAccessDeniedException();
        }

        return new DelegatedTaskWriteResult(id, version.ToString(CultureInfo.InvariantCulture), true);
    }

    private static async Task<TaskDto> PrepareTaskAsync(KanbanDbContext db, McpMutationTransaction module,
        int workspaceId, DelegatedTaskCommand command, CancellationToken cancellationToken)
    {
        if (command is CreateDelegatedTask create)
        {
            if (!await db.Boards.AnyAsync(board => board.Id == create.BoardId &&
                board.WorkspaceId == workspaceId && board.ArchivedAt == null, cancellationToken))
            {
                throw new DelegatedAccessDeniedException();
            }

            return new TaskDto
            {
                BoardId = create.BoardId,
                Category = create.Column,
                Title = create.Title,
                Description = create.Description,
                StartAt = create.StartAt,
                DueAt = create.DueAt,
                EndAt = create.EndAt,
                ReminderOffsetMinutes = create.ReminderOffsetMinutes
            };
        }

        var (taskId, expectedVersion) = command switch
        {
            UpdateDelegatedTask update => (update.TaskId, update.ExpectedVersion),
            CompleteDelegatedTask complete => (complete.TaskId, complete.ExpectedVersion),
            MoveDelegatedTask move => (move.TaskId, move.ExpectedVersion),
            _ => throw new DelegatedRequestException()
        };
        var version = await module.LockTaskAsync(workspaceId, taskId, cancellationToken)
            ?? throw new DelegatedAccessDeniedException();
        if (version != DelegatedTaskCommandValidation.Version(expectedVersion))
        {
            throw new DelegatedWriteConflictException();
        }

        var entity = await db.Tasks.SingleAsync(task => task.Id == taskId, cancellationToken);
        if (entity.RecurrenceKind != "None" || entity.RecurrenceSourceTaskId is not null)
        {
            throw new DelegatedRequestException();
        }

        // This is a fresh, locked full snapshot. Only allowlisted fields are changed;
        // the shared save keeps tags, presentation fields and child collections intact.
        var result = ToDto(entity);
        if (command is UpdateDelegatedTask edit)
        {
            ApplyChanges(result, edit.Changes);
        }
        else if (command is MoveDelegatedTask move)
        {
            result.BoardId = move.BoardId;
            result.Category = move.Column;
        }
        else
        {
            result.FinishedAt ??= DateTimeOffset.UtcNow;
        }

        return result;
    }

    private static void ApplyChanges(TaskDto task, DelegatedTaskChanges changes)
    {
        if (changes.Title.IsSpecified)
        {
            task.Title = changes.Title.Value!;
        }

        if (changes.Description.IsSpecified)
        {
            task.Description = changes.Description.Value!;
        }

        if (changes.StartAt.IsSpecified)
        {
            task.StartAt = changes.StartAt.Value;
        }

        if (changes.DueAt.IsSpecified)
        {
            task.DueAt = changes.DueAt.Value;
        }

        if (changes.EndAt.IsSpecified)
        {
            task.EndAt = changes.EndAt.Value;
        }

        if (changes.ReminderOffsetMinutes.IsSpecified)
        {
            task.ReminderOffsetMinutes = changes.ReminderOffsetMinutes.Value;
        }
    }
}
