namespace KanbanTasker.AI.OpenAI;

public sealed class OpenAiOptions
{
    public string ApiKey { get; set; } = string.Empty;
    public string Model { get; set; } = "gpt-5.6-luna";
    public int MaxOutputTokens { get; set; } = 2_000;
}
