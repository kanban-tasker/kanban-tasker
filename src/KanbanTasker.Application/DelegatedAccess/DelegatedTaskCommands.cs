using System.Globalization;

namespace KanbanTasker.Application.DelegatedAccess;

public readonly record struct TaskFieldChange<T>(bool IsSpecified, T Value);

public sealed record DelegatedTaskChanges(
    TaskFieldChange<string?> Title = default,
    TaskFieldChange<string?> Description = default,
    TaskFieldChange<DateTimeOffset?> StartAt = default,
    TaskFieldChange<DateTimeOffset?> DueAt = default,
    TaskFieldChange<DateTimeOffset?> EndAt = default,
    TaskFieldChange<int> ReminderOffsetMinutes = default);

public abstract record DelegatedTaskCommand(string OperationKey)
{
    public abstract string Operation { get; }
    public abstract string Scope { get; }
}

public sealed record CreateDelegatedTask(string OperationKey, int BoardId, string Column, string Title,
    string Description = "", DateTimeOffset? StartAt = null, DateTimeOffset? DueAt = null,
    DateTimeOffset? EndAt = null, int ReminderOffsetMinutes = -1) : DelegatedTaskCommand(OperationKey)
{
    public override string Operation => "create_task";
    public override string Scope => DelegatedScopes.CreateTask;
}

public sealed record UpdateDelegatedTask(string OperationKey, int TaskId, string ExpectedVersion,
    DelegatedTaskChanges Changes) : DelegatedTaskCommand(OperationKey)
{
    public override string Operation => "update_task";
    public override string Scope => DelegatedScopes.UpdateTask;
}

public sealed record CompleteDelegatedTask(string OperationKey, int TaskId, string ExpectedVersion)
    : DelegatedTaskCommand(OperationKey)
{
    public override string Operation => "complete_task";
    public override string Scope => DelegatedScopes.UpdateTask;
}

public sealed record MoveDelegatedTask(string OperationKey, int TaskId, string ExpectedVersion,
    int BoardId, string Column, int? BeforeTaskId = null, int? AfterTaskId = null)
    : DelegatedTaskCommand(OperationKey)
{
    public override string Operation => "move_task";
    public override string Scope => DelegatedScopes.MoveTask;
}

public sealed record DelegatedTaskWriteResult(int TaskId, string Version, bool Replayed);

public sealed class DelegatedWriteConflictException : Exception;
public sealed class DelegatedOperationExpiredException : Exception;

public interface IDelegatedTaskMutations
{
    Task<DelegatedTaskWriteResult> SaveAsync(DelegatedExecutionContext context, int workspaceId,
        DelegatedTaskCommand command, CancellationToken cancellationToken);
}

public static class DelegatedTaskCommandValidation
{
    public static DelegatedTaskCommand Normalize(DelegatedTaskCommand command)
    {
        ValidateOperationKey(command.OperationKey);

        return command switch
        {
            CreateDelegatedTask create => NormalizeCreate(create),
            UpdateDelegatedTask update => NormalizeUpdate(update),
            MoveDelegatedTask move => NormalizeMove(move),
            CompleteDelegatedTask complete when complete.TaskId > 0 => complete with
            {
                ExpectedVersion = Version(complete.ExpectedVersion).ToString(CultureInfo.InvariantCulture)
            },
            _ => throw new DelegatedRequestException()
        };
    }

    public static void ValidateOperationKey(string operationKey)
    {
        if (string.IsNullOrEmpty(operationKey) || operationKey.Length > 128 ||
            operationKey.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_'))
        {
            throw new DelegatedRequestException();
        }
    }

    public static long Version(string value)
    {
        return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var version) && version > 0
            ? version
            : throw new DelegatedRequestException();
    }

    private static CreateDelegatedTask NormalizeCreate(CreateDelegatedTask command)
    {
        if (command.BoardId <= 0 || string.IsNullOrWhiteSpace(command.Column) || command.Column.Length > 240)
        {
            throw new DelegatedRequestException();
        }

        return command with
        {
            Title = Title(command.Title),
            Description = Description(command.Description),
            Column = command.Column,
            StartAt = command.StartAt?.ToUniversalTime(),
            DueAt = command.DueAt?.ToUniversalTime(),
            EndAt = command.EndAt?.ToUniversalTime(),
            ReminderOffsetMinutes = Reminder(command.ReminderOffsetMinutes)
        };
    }

    private static MoveDelegatedTask NormalizeMove(MoveDelegatedTask command)
    {
        if (command.TaskId <= 0 || command.BoardId <= 0 || string.IsNullOrWhiteSpace(command.Column) ||
            command.Column.Length > 240 || command.BeforeTaskId is <= 0 || command.AfterTaskId is <= 0)
        {
            throw new DelegatedRequestException();
        }

        return command with
        {
            ExpectedVersion = Version(command.ExpectedVersion).ToString(CultureInfo.InvariantCulture),
            Column = command.Column
        };
    }

    private static UpdateDelegatedTask NormalizeUpdate(UpdateDelegatedTask command)
    {
        if (command.TaskId <= 0 || command.Changes is null)
        {
            throw new DelegatedRequestException();
        }

        var changes = command.Changes;
        if (!HasChanges(changes))
        {
            throw new DelegatedRequestException();
        }

        return command with
        {
            ExpectedVersion = Version(command.ExpectedVersion).ToString(CultureInfo.InvariantCulture),
            Changes = changes with
            {
                Title = changes.Title.IsSpecified ? new(true, Title(changes.Title.Value)) : default,
                Description = changes.Description.IsSpecified ? new(true, Description(changes.Description.Value)) : default,
                StartAt = NormalizeDate(changes.StartAt),
                DueAt = NormalizeDate(changes.DueAt),
                EndAt = NormalizeDate(changes.EndAt),
                ReminderOffsetMinutes = changes.ReminderOffsetMinutes.IsSpecified
                    ? new(true, Reminder(changes.ReminderOffsetMinutes.Value)) : default
            }
        };
    }

    private static bool HasChanges(DelegatedTaskChanges changes)
        => changes.Title.IsSpecified || changes.Description.IsSpecified || changes.StartAt.IsSpecified ||
           changes.DueAt.IsSpecified || changes.EndAt.IsSpecified || changes.ReminderOffsetMinutes.IsSpecified;

    private static TaskFieldChange<DateTimeOffset?> NormalizeDate(TaskFieldChange<DateTimeOffset?> value)
        => value.IsSpecified ? new(true, value.Value?.ToUniversalTime()) : default;

    private static string Title(string? value)
        => !string.IsNullOrWhiteSpace(value) && value.Trim().Length <= 240 ? value.Trim() : throw new DelegatedRequestException();

    private static string Description(string? value)
        => value is null ? string.Empty : value.Length <= 8000 ? value : throw new DelegatedRequestException();

    private static int Reminder(int value)
        => value is >= -1 and <= 525600 ? value : throw new DelegatedRequestException();
}
