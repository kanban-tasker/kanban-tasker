using System.Globalization;
using System.Text.RegularExpressions;

namespace KanbanTasker.Presentation.Models;

public static partial class KoraTaskLink
{
    public static BoardNavigationRequest? Parse(string? value)
    {
        var match = Pattern().Match(value ?? string.Empty);
        if (!match.Success) return null;
        var ids = new int[3];
        for (var i = 0; i < ids.Length; i++)
        {
            if (!int.TryParse(match.Groups[i + 1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out ids[i])) return null;
        }
        return new BoardNavigationRequest(ids[0], ids[2], ids[1], NotifyWhenTargetUnavailable: true);
    }

    [GeneratedRegex(@"\A/boards\?workspaceId=([1-9][0-9]*)&taskId=([1-9][0-9]*)&boardId=([1-9][0-9]*)\z")]
    private static partial Regex Pattern();
}
