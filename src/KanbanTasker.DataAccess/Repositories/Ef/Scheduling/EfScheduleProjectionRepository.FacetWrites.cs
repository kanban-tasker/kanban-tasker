using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfScheduleProjectionRepository
{
    private static async Task<int> AppendFacetsAsync(KanbanDbContext db, ScheduleProjectionEntity projection,
        IReadOnlyList<ScheduleProjectedOccurrence> occurrences, ScheduleProjectionLimits limits, long retainedFacets,
        CancellationToken cancellationToken)
    {
        // Recurring occurrences reuse a task's metadata. Split its tags once, not once per occurrence.
        var candidates = occurrences.Select(row => row.Occurrence).DistinctBy(row => (row.WorkspaceId, row.TaskId))
            .SelectMany(Facets).DistinctBy(row => row.KeyHash).ToDictionary(row => row.KeyHash);
        foreach (var keys in candidates.Keys.ToArray().Chunk(500))
        {
            var existing = await db.ScheduleProjectionFacets.Where(row => row.ProjectionId == projection.Id && keys.Contains(row.KeyHash))
                .Select(row => row.KeyHash).ToListAsync(cancellationToken);
            foreach (var key in existing) candidates.Remove(key);
        }
        var count = candidates.Count;
        var accountCount = await db.ScheduleProjections.Where(row => row.UserProfileId == projection.UserProfileId)
            .SumAsync(row => row.FacetCount, cancellationToken);
        if (projection.FacetCount + count > limits.MaximumProjectionFacets ||
            accountCount + count > limits.MaximumAccountFacets || retainedFacets + count > limits.MaximumRetainedFacets)
            throw Error("paging_projection_limit", "This calendar's filter choices exceed its storage budget. Narrow the date window or filters.");
        var ordinal = projection.FacetCount;
        foreach (var facet in candidates.Values)
        {
            facet.ProjectionId = projection.Id;
            facet.Ordinal = ++ordinal;
            db.ScheduleProjectionFacets.Add(facet);
        }
        return count;
    }

    private static IEnumerable<ScheduleProjectionFacetEntity> Facets(ScheduleOccurrenceDto occurrence)
    {
        yield return Facet("boards", string.IsNullOrWhiteSpace(occurrence.BoardName) ? $"Board {occurrence.BoardId}" : occurrence.BoardName,
            occurrence.BoardId.ToString(CultureInfo.InvariantCulture), occurrence.BoardId, occurrence.WorkspaceId);
        if (!string.IsNullOrWhiteSpace(occurrence.ColumnName)) yield return Facet("columns", occurrence.ColumnName);
        if (!string.IsNullOrWhiteSpace(occurrence.Priority)) yield return Facet("priorities", occurrence.Priority);
        foreach (var tag in occurrence.Tags.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            yield return Facet("tags", tag);
    }

    private static ScheduleProjectionFacetEntity Facet(string kind, string value, string? identity = null,
        int? boardId = null, int? workspaceId = null)
    {
        if (value.Length > 2000) throw Error("paging_projection_limit", "A calendar filter value exceeds the supported size.");
        var normalized = value.ToUpperInvariant();
        return new()
        {
            Kind = kind,
            KeyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{kind}:{identity ?? normalized}"))),
            Value = value,
            NormalizedValue = normalized,
            Rank = kind == "priorities" ? normalized switch { "CRITICAL" => 0, "HIGH" => 1, "MEDIUM" => 2, "LOW" => 3, "NONE" => 4, _ => 5 } : 0,
            BoardId = boardId,
            WorkspaceId = workspaceId
        };
    }
}
