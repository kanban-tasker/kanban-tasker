using System;
using System.Linq;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Models;

public static class KoraReadResultContent
{
    public static string ForMessage(AiConversationMessageDto message)
    {
        if (!string.Equals(message.Role, "assistant", StringComparison.OrdinalIgnoreCase)) return message.Content;
        var completed = message.Actions
            .Where(action => action.Status is "applied" or "failed")
            .Where(action => !string.IsNullOrWhiteSpace(action.ResultContent))
            .ToArray();
        if (!completed.Any(action => action.Name is "search_tasks" or "list_boards")) return message.Content;
        // A mixed search/mutation exchange must not lose the other completed outcomes.
        var results = completed
            .Select(action => action.ResultContent)
            .Distinct()
            .ToArray();
        // The deterministic result replaces the tool-call placeholder/preamble, not a second answer.
        return results.Length > 0 ? string.Join("\n\n", results) : message.Content;
    }
}
