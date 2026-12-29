using KanbanTasker.Shared.Models.Common;

namespace KanbanTasker.Application.Kanban;

public sealed class BoardValidationException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;

    public static BoardInputValidationResult Validate(string? name, string? description)
    {
        var result = BoardInputPolicy.Validate(name, description);
        if (!result.IsValid)
        {
            throw new BoardValidationException(result.ErrorCode!, result.ErrorMessage!);
        }

        return result;
    }
}
