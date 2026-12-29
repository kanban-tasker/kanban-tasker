using System;
using System.Collections.Generic;
using System.Globalization;

namespace KanbanTasker.Shared.Services;

public sealed class AppNotificationInvokedEventArgs : EventArgs
{
    private const string OpenTaskAction = "open-task";

    public AppNotificationInvokedEventArgs(int? workspaceId = null, int? boardId = null, int? taskId = null)
    {
        WorkspaceId = workspaceId;
        BoardId = boardId;
        TaskId = taskId;
    }

    public int? WorkspaceId { get; }

    public int? BoardId { get; }

    public int? TaskId { get; }

    public bool HasTaskTarget => BoardId is > 0 && TaskId is > 0;

    public static AppNotificationInvokedEventArgs Parse(string? arguments)
    {
        return ParseValues(ParseQuery(arguments));
    }

    public static AppNotificationInvokedEventArgs Parse(IDictionary<string, string>? arguments)
    {
        var values = arguments is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(arguments, StringComparer.Ordinal);
        return ParseValues(values);
    }

    private static AppNotificationInvokedEventArgs ParseValues(IReadOnlyDictionary<string, string> values)
    {
        if (!values.TryGetValue("action", out var action)
            || !string.Equals(action, OpenTaskAction, StringComparison.Ordinal))
        {
            return new AppNotificationInvokedEventArgs();
        }

        var boardId = ParsePositiveInt(values, "boardId");
        var taskId = ParsePositiveInt(values, "taskId");
        if (boardId is null || taskId is null)
        {
            return new AppNotificationInvokedEventArgs();
        }

        return new AppNotificationInvokedEventArgs(
            ParsePositiveInt(values, "workspaceId"),
            boardId,
            taskId);
    }

    public static IReadOnlyDictionary<string, string> CreateTaskArguments(
        int? workspaceId,
        int boardId,
        int taskId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(boardId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(taskId);

        var arguments = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["action"] = OpenTaskAction,
            ["boardId"] = boardId.ToString(CultureInfo.InvariantCulture),
            ["taskId"] = taskId.ToString(CultureInfo.InvariantCulture)
        };

        if (workspaceId is > 0)
        {
            arguments["workspaceId"] = workspaceId.Value.ToString(CultureInfo.InvariantCulture);
        }

        return arguments;
    }

    private static int? ParsePositiveInt(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value)
        && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
        && parsed > 0
            ? parsed
            : null;

    private static IReadOnlyDictionary<string, string> ParseQuery(string? arguments)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var duplicateKeys = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(arguments))
        {
            return values;
        }

        foreach (var pair in arguments.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }

            if (!TryDecode(pair[..separator], out var key)
                || !TryDecode(pair[(separator + 1)..], out var decodedValue))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(key) || duplicateKeys.Contains(key))
            {
                continue;
            }

            if (values.Remove(key))
            {
                duplicateKeys.Add(key);
                continue;
            }

            values[key] = decodedValue;
        }

        return values;
    }

    private static bool TryDecode(string value, out string decoded)
    {
        try
        {
            decoded = Uri.UnescapeDataString(value.Replace('+', ' '));
            return true;
        }
        catch (UriFormatException)
        {
            decoded = string.Empty;
            return false;
        }
    }
}
