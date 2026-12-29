using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KanbanTasker.Application.Paging;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Models;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Application.Agenda;

public sealed record SchedulePageResult(PageDto<ScheduleOccurrenceDto>? Page, ScheduleProjectionStatusDto? Preparation);

public sealed partial class ScheduleProjectionService(
    IScheduleProjectionRepository repository,
    IPageCursorCodec cursors,
    IOptions<ScheduleProjectionOptions> options)
{
    public async Task<SchedulePageResult> ReadAsync(int accountId, AgendaQuery query, PageRequest page, Guid? projectionId, CancellationToken cancellationToken,
        ScheduleOccurrenceSeekQuery? occurrenceSeek = null)
    {
        query = Normalize(query);
        if (page.PageSize is < 1 or > 100 || page.Cursor?.Length > 4096)
            throw Invalid("The page request is invalid.");
        var seek = NormalizeOccurrenceSeek(occurrenceSeek, projectionId);
        var binding = OccurrenceSeekBinding(Binding(accountId, query, page.PageSize), seek);
        PageCursorState? cursor = null;
        if (!string.IsNullOrEmpty(page.Cursor))
        {
            cursor = cursors.Unprotect(page.Cursor);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(binding), Encoding.UTF8.GetBytes(cursor.Binding)) ||
                !Guid.TryParseExact(cursor.Version, "N", out var cursorProjection) ||
                (projectionId.HasValue && projectionId != cursorProjection))
                throw new CollectionPageException("paging_cursor_invalid", "The page cursor does not match this request.");
            projectionId = cursorProjection;
        }

        var state = projectionId.HasValue
            ? await repository.GetStatusAsync(accountId, projectionId.Value, cancellationToken)
                ?? throw new CollectionPageException("paging_collection_changed", "Calendar results are no longer available. Refresh this view.")
            : await repository.GetOrCreateAsync(accountId, query, options.Value.Limits(), cancellationToken);
        // Even an explicitly supplied projection must belong to this exact query. The
        // repository checks ownership/version; its request binding is returned separately.
        if (projectionId.HasValue)
            await repository.RequireQueryAsync(accountId, projectionId.Value, query, cancellationToken);
        RequireOccurrenceVersion(state.SourceVersion, seek);
        if (state.Status != "ready") return new(null, Status(state));
        var result = await repository.ReadPageAsync(accountId, state.Id, page.PageSize, cursor?.Position, cancellationToken, seek);
        var next = result.Next is null ? null : cursors.Protect(new(binding, state.Id.ToString("N"), result.Next));
        return new(new(result.Items, next, result.Version, result.TotalCount,
            IsAnchoredWindow: seek.AnchorOccurrenceOrdinal.HasValue || seek.BeforeOccurrenceOrdinal.HasValue, ProjectionId: state.Id)
        {
            TagDisplay = result.TagDisplay
        }, null);
    }

    public async Task<ScheduleProjectionStatusDto?> StatusAsync(int accountId, Guid projectionId, CancellationToken cancellationToken)
    {
        var state = await repository.GetStatusAsync(accountId, projectionId, cancellationToken);
        return state is null ? null : Status(state);
    }

    private AgendaQuery Normalize(AgendaQuery query)
    {
        if (query.AnchorTaskId is not null || query.BeforeTaskId is not null)
            throw Invalid("Calendar occurrence reads require projection occurrence ordinals, not task anchors.");
        if (!Enum.IsDefined(query.Scope) || !Enum.IsDefined(query.DisplayMode) ||
            (query.Scope == AgendaScope.Current && query.WorkspaceId is not > 0) || query.BoardId is <= 0 ||
            query.From is null || query.To is null || query.To <= query.From ||
            query.To - query.From > TimeSpan.FromDays(options.Value.MaximumWindowDays) ||
            query.From.Value.UtcDateTime < DateTime.MinValue.AddDays(2) || query.To.Value.UtcDateTime > DateTime.MaxValue.AddDays(-2))
            throw Invalid("Provide an authorized scope and explicit calendar window of at most the configured maximum days.");
        var zone = ScheduleTimeZone.Resolve(query.TimeZoneId);
        var normalized = new AgendaQuery
        {
            Scope = query.Scope,
            WorkspaceId = query.Scope == AgendaScope.Current ? query.WorkspaceId : null,
            BoardId = query.BoardId,
            From = query.From,
            To = query.To,
            Query = query.Query?.Trim() ?? string.Empty,
            Priority = query.Priority?.Trim() ?? string.Empty,
            ColumnName = query.ColumnName?.Trim() ?? string.Empty,
            Tag = query.Tag?.Trim() ?? string.Empty,
            DisplayMode = query.DisplayMode,
            IncludeArchived = query.IncludeArchived,
            ExcludeCompleted = query.ExcludeCompleted,
            TimeZoneId = zone?.Id
        };
        if (normalized.Query.Length > 500 || normalized.Priority.Length > 100 || normalized.ColumnName.Length > 200 || normalized.Tag.Length > 100)
            throw Invalid("The calendar filters are invalid.");
        return normalized;
    }

    private static string Binding(int accountId, AgendaQuery query, int pageSize) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { accountId, query, pageSize, collection = "schedule", version = 1 }))));

    private static ScheduleProjectionStatusDto Status(ScheduleProjectionState state) => new(
        state.Id, state.Status, $"/api/v1/agenda/schedule/projections/{state.Id:D}", state.ProcessedTaskCount,
        state.ItemCount, string.IsNullOrEmpty(state.ErrorCode) ? null : state.ErrorCode,
        new DateTimeOffset(DateTime.SpecifyKind(state.ExpiresAt, DateTimeKind.Utc)));

    private static CollectionPageException Invalid(string message) => new("paging_request_invalid", message);
}
