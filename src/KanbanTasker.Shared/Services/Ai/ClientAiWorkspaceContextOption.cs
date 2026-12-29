namespace KanbanTasker.Shared.Services;

public sealed class ClientAiWorkspaceContextOption(int? boardId, string name)
{
    public static ClientAiWorkspaceContextOption AllBoards { get; } = new(null, "All boards");

    public int? BoardId { get; } = boardId;

    public int SelectionKey => BoardId ?? 0;

    public string Name { get; } = name;

    public bool IsAllBoards => BoardId is null;
}
