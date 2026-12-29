namespace KanbanTasker.Shared.Dto;

/// <summary>Display-only resolution of a raw tag reference within an authorized response.</summary>
public sealed record TagDisplayDto(int WorkspaceId, string RawName, int? TagId, string Name, string? ColorHex);
