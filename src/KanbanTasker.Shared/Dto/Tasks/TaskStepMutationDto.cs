using System.ComponentModel.DataAnnotations;

namespace KanbanTasker.Shared.Dto;

public sealed record TaskStepCompletionRequestDto([Required] bool? IsComplete);

// ExpectedTitle is the title the user began editing, not a freshly fetched replacement.
// This value precondition needs no database-specific rowversion or schema migration.
public sealed record TaskStepTitleRequestDto(string? Title, string? ExpectedTitle);
