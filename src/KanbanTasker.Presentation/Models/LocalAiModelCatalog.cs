using System;
using System.Collections.Generic;

namespace KanbanTasker.Presentation.Models;

public static class LocalAiModelCatalog
{
    public const string DefaultModelId = "gpt-5-mini";

    public static IReadOnlyList<LocalAiModelOption> Options { get; } =
    [
        new(DefaultModelId, "GPT-5 mini (recommended)"),
        new("gpt-5", "GPT-5"),
        new("gpt-5-nano", "GPT-5 nano")
    ];

    public static string NormalizeModelId(string? value)
    {
        var candidate = string.IsNullOrWhiteSpace(value) ? DefaultModelId : value.Trim();
        foreach (var option in Options)
        {
            if (string.Equals(option.ModelId, candidate, StringComparison.OrdinalIgnoreCase))
            {
                return option.ModelId;
            }
        }

        return DefaultModelId;
    }
}
