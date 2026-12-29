using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

/// <summary>Stores request identities only, never prompts, provider responses or credentials.</summary>
public sealed class AiExchangeRecoveryStore(ISettingsService? settings, string backendOrigin)
{
    private readonly string _key = "Kora.ExchangeRecovery.v1." + Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(backendOrigin.Trim().TrimEnd('/').ToLowerInvariant())));
    private List<AiExchangeRecoveryEntry> _memory = [];

    public AiExchangeRecoveryEntry? Find(int accountId, int workspaceId, long conversationId) =>
        Read().FirstOrDefault(item => item.AccountId == accountId && item.WorkspaceId == workspaceId
            && item.ConversationId == conversationId);

    public void Save(AiExchangeRecoveryEntry entry)
    {
        var items = Read();
        items.RemoveAll(item => item.AccountId == entry.AccountId && item.WorkspaceId == entry.WorkspaceId
            && item.ConversationId == entry.ConversationId);
        if (items.Count >= 32)
            throw new InvalidOperationException("Too many Kora requests await recovery. Check an existing request before sending another.");

        items.Add(entry);
        Write(items);
    }

    public void Remove(AiExchangeRecoveryEntry entry)
    {
        var items = Read();
        items.RemoveAll(item => item == entry);
        Write(items);
    }

    private List<AiExchangeRecoveryEntry> Read()
    {
        var entries = settings is null ? _memory : JsonSerializer.Deserialize<List<AiExchangeRecoveryEntry>>(
            settings.Get(_key, "[]")) ?? [];
        if (entries.Count > 32) throw new InvalidOperationException("The Kora recovery registry needs attention.");
        return entries.Where(item => item.CreatedAt > DateTimeOffset.UtcNow.AddDays(-30)).ToList();
    }

    private void Write(List<AiExchangeRecoveryEntry> items)
    {
        settings?.Set(_key, JsonSerializer.Serialize(items));
        _memory = items;
    }
}

public sealed record AiExchangeRecoveryEntry(int AccountId, int WorkspaceId, long ConversationId,
    string ClientMessageId, DateTimeOffset CreatedAt, DateTimeOffset NextCheckAt, bool Terminal = false);
