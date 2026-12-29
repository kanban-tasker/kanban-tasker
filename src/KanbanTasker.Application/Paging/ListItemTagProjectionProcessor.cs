using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Application.Paging;

public sealed class ListItemTagProjectionProcessor(IListItemTagProjectionRepository repository,
    IOptions<ListItemTagProjectionOptions> options)
{
    public Task<ListItemTagProjectionOutcome> AdvanceAsync(int listId, int batchSize,
        CancellationToken cancellationToken) => repository.AdvanceAsync(listId, batchSize, Parse,
            options.Value.MaximumRetryAgeHours, cancellationToken);

    public static IReadOnlyList<ListItemTagMembership> Parse(string source)
    {
        if (source.Length > 2000) throw new ArgumentException("List tag text exceeds its existing storage contract.", nameof(source));
        var result = new List<ListItemTagMembership>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in source.Split(','))
        {
            var value = TrimAndroidWhitespace(part);
            if (value.Length == 0) continue;
            var normalized = value.ToUpperInvariant();
            if (seen.Add(normalized)) result.Add(Create(value, normalized, false));
        }
        if (result.Count == 0) result.Add(Create(string.Empty, string.Empty, true));
        return result;
    }

    private static ListItemTagMembership Create(string value, string normalized, bool untagged)
    {
        var identity = (untagged ? "none:" : "tag:") + normalized;
        var prefixLength = Math.Min(normalized.Length, 128);
        if (prefixLength < normalized.Length && char.IsHighSurrogate(normalized[prefixLength - 1])) prefixLength--;
        return new(value, normalized, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))),
            normalized[..prefixLength], untagged);
    }

    private static string TrimAndroidWhitespace(string value)
    {
        var start = 0;
        var end = value.Length;
        while (start < end && IsAndroidWhitespace(value[start])) start++;
        while (end > start && IsAndroidWhitespace(value[end - 1])) end--;
        return value[start..end];
    }

    // Kotlin/JVM Char.isWhitespace includes Java whitespace and space characters.
    // In particular, trim includes NBSP and U+001C..001F but does not include NEL.
    private static bool IsAndroidWhitespace(char value) => value is >= '\u0009' and <= '\u000D'
        or >= '\u001C' and <= '\u001F' || char.GetUnicodeCategory(value) is
            UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
}
