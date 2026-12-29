using KanbanTasker.Shared.Dto;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KanbanTasker.Services.MicrosoftTodo;

public sealed class MicrosoftTodoGraphClient(
    HttpClient httpClient,
    IMicrosoftTodoGraphTokenProvider tokenProvider) : IMicrosoftTodoGraphClient
{
    private const string GraphBase = "https://graph.microsoft.com/v1.0";
    private static readonly string[] Scopes = ["User.Read", "Tasks.ReadWrite"];
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public Task<string?> GetSignedInAccountAsync(CancellationToken cancellationToken = default) =>
        tokenProvider.GetSignedInAccountAsync(Scopes, cancellationToken);

    public async Task<IReadOnlyList<MicrosoftTodoListCacheDto>> GetListsAsync(CancellationToken cancellationToken = default)
    {
        var lists = await GetCollectionAsync<TodoListWire>("/me/todo/lists", cancellationToken);
        return lists.Select(list => new MicrosoftTodoListCacheDto
        {
            ExternalListId = list.Id,
            DisplayName = list.DisplayName,
            LastRefreshedAt = DateTimeOffset.Now
        }).ToList();
    }

    public async Task<IReadOnlyList<MicrosoftTodoTaskCacheDto>> GetTasksAsync(MicrosoftTodoListCacheDto list, CancellationToken cancellationToken = default)
    {
        var tasks = await GetCollectionAsync<TodoTaskWire>($"/me/todo/lists/{Uri.EscapeDataString(list.ExternalListId)}/tasks?$top=100", cancellationToken);
        var results = new List<MicrosoftTodoTaskCacheDto>();
        foreach (var task in tasks)
        {
            var checklist = await GetChecklistItemsAsync(list.ExternalListId, task.Id, cancellationToken);
            results.Add(ToCacheDto(task, list, checklist));
        }

        return results;
    }

    public async Task<MicrosoftTodoTaskCacheDto> GetTaskAsync(string listId, string taskId, string listName = "", CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(
            HttpMethod.Get,
            $"/me/todo/lists/{Uri.EscapeDataString(listId)}/tasks/{Uri.EscapeDataString(taskId)}",
            cancellationToken);
        var task = await ReadAsync<TodoTaskWire>(response, cancellationToken);
        var checklist = await GetChecklistItemsAsync(listId, taskId, cancellationToken);
        return ToCacheDto(task, new MicrosoftTodoListCacheDto
        {
            ExternalListId = listId,
            DisplayName = listName,
            LastRefreshedAt = DateTimeOffset.Now
        }, checklist);
    }

    public async Task<IReadOnlyList<MicrosoftTodoChecklistItemDto>> GetChecklistItemsAsync(string listId, string taskId, CancellationToken cancellationToken = default)
    {
        var items = await GetCollectionAsync<ChecklistItemWire>(
            $"/me/todo/lists/{Uri.EscapeDataString(listId)}/tasks/{Uri.EscapeDataString(taskId)}/checklistItems",
            cancellationToken);
        return items.Select(ToChecklistDto).ToList();
    }

    public async Task<MicrosoftTodoTaskCacheDto> SetTaskCompletedAsync(MicrosoftTodoTaskCacheDto task, bool isCompleted, CancellationToken cancellationToken = default)
    {
        var payload = new { status = isCompleted ? "completed" : "notStarted" };
        var response = await SendJsonAsync(
            HttpMethod.Patch,
            $"/me/todo/lists/{Uri.EscapeDataString(task.ExternalListId)}/tasks/{Uri.EscapeDataString(task.ExternalTaskId)}",
            payload,
            cancellationToken);
        var updated = await ReadAsync<TodoTaskWire>(response, cancellationToken);
        var checklist = await GetChecklistItemsAsync(task.ExternalListId, task.ExternalTaskId, cancellationToken);
        return ToCacheDto(updated, new MicrosoftTodoListCacheDto
        {
            ExternalListId = task.ExternalListId,
            DisplayName = task.ExternalListName,
            LastRefreshedAt = DateTimeOffset.Now
        }, checklist);
    }

    private async Task<List<T>> GetCollectionAsync<T>(string relativePath, CancellationToken cancellationToken)
    {
        var values = new List<T>();
        string? next = relativePath;
        while (!string.IsNullOrWhiteSpace(next))
        {
            var response = await SendAsync(HttpMethod.Get, next, cancellationToken);
            var payload = await ReadAsync<GraphCollection<T>>(response, cancellationToken);
            values.AddRange(payload.Value);
            next = payload.NextLink;
        }

        return values;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string relativePathOrUrl, CancellationToken cancellationToken)
    {
        var requestUri = relativePathOrUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? relativePathOrUrl
            : $"{GraphBase}{relativePathOrUrl}";
        using var request = new HttpRequestMessage(method, requestUri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await tokenProvider.GetAccessTokenAsync(Scopes, cancellationToken));
        var response = await httpClient.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return response;
    }

    private async Task<HttpResponseMessage> SendJsonAsync<T>(HttpMethod method, string relativePathOrUrl, T payload, CancellationToken cancellationToken)
    {
        var requestUri = relativePathOrUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? relativePathOrUrl
            : $"{GraphBase}{relativePathOrUrl}";
        using var request = new HttpRequestMessage(method, requestUri)
        {
            Content = JsonContent.Create(payload, options: JsonOptions)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await tokenProvider.GetAccessTokenAsync(Scopes, cancellationToken));
        var response = await httpClient.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return response;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        throw new MicrosoftTodoGraphException(response.StatusCode, body);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException("Microsoft To Do returned an empty response.");
    }

    private static MicrosoftTodoTaskCacheDto ToCacheDto(TodoTaskWire task, MicrosoftTodoListCacheDto list, IReadOnlyList<MicrosoftTodoChecklistItemDto> checklist) => new()
    {
        ExternalListId = list.ExternalListId,
        ExternalListName = list.DisplayName,
        ExternalTaskId = task.Id,
        ETag = task.ETag ?? string.Empty,
        Title = task.Title ?? string.Empty,
        Body = task.Body?.Content ?? string.Empty,
        Importance = task.Importance ?? "normal",
        Status = task.Status ?? "notStarted",
        Categories = string.Join(", ", task.Categories ?? []),
        CreatedAt = task.CreatedDateTime,
        LastModifiedAt = task.LastModifiedDateTime,
        StartAt = FromDateTimeTimeZone(task.StartDateTime),
        DueAt = FromDateTimeTimeZone(task.DueDateTime),
        ReminderAt = FromDateTimeTimeZone(task.ReminderDateTime),
        IsReminderOn = task.IsReminderOn,
        ChecklistCount = checklist.Count,
        CompletedChecklistCount = checklist.Count(item => item.IsChecked),
        LastRefreshedAt = DateTimeOffset.Now
    };

    private static MicrosoftTodoChecklistItemDto ToChecklistDto(ChecklistItemWire item) => new()
    {
        ExternalId = item.Id,
        Title = item.DisplayName ?? string.Empty,
        IsChecked = item.IsChecked,
        LastModifiedAt = item.LastModifiedDateTime
    };

    private static DateTimeOffset? FromDateTimeTimeZone(DateTimeTimeZoneWire? value)
    {
        if (value?.DateTime == null)
        {
            return null;
        }

        return DateTimeOffset.TryParse(value.DateTime, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed)
            ? parsed
            : null;
    }

    private sealed class GraphCollection<T>
    {
        [JsonPropertyName("@odata.nextLink")]
        public string? NextLink { get; set; }
        public List<T> Value { get; set; } = [];
    }

    private sealed class TodoListWire
    {
        public string Id { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
    }

    private sealed class TodoTaskWire
    {
        [JsonPropertyName("@odata.etag")]
        public string? ETag { get; set; }
        public string Id { get; set; } = string.Empty;
        public string? Title { get; set; }
        public ItemBodyWire? Body { get; set; }
        public string? Importance { get; set; }
        public string? Status { get; set; }
        public List<string>? Categories { get; set; }
        public DateTimeOffset? CreatedDateTime { get; set; }
        public DateTimeOffset? LastModifiedDateTime { get; set; }
        public DateTimeTimeZoneWire? StartDateTime { get; set; }
        public DateTimeTimeZoneWire? DueDateTime { get; set; }
        public DateTimeTimeZoneWire? ReminderDateTime { get; set; }
        public bool IsReminderOn { get; set; }
    }

    private sealed class ItemBodyWire
    {
        public string? Content { get; set; }
    }

    private sealed class DateTimeTimeZoneWire
    {
        public string? DateTime { get; set; }
        public string? TimeZone { get; set; }
    }

    private sealed class ChecklistItemWire
    {
        public string Id { get; set; } = string.Empty;
        public string? DisplayName { get; set; }
        public bool IsChecked { get; set; }
        public DateTimeOffset? LastModifiedDateTime { get; set; }
    }
}
