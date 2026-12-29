using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Services;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Services.MicrosoftTodo;

public sealed class MicrosoftTodoReturnCoordinator(
    INavigationService navigationService,
    ILoggerService logger,
    Configuration.ClientEnvironmentOptions clientEnvironment) : IMicrosoftTodoReturnCoordinator
{
    private readonly ConcurrentQueue<Uri> _pendingUris = new();
    private string? _statusMessage;

    public void QueueActivationUri(Uri uri)
    {
        if (IsMicrosoftTodoUri(uri))
        {
            _pendingUris.Enqueue(uri);
        }
    }

    public Task ProcessPendingAsync(CancellationToken cancellationToken = default)
    {
        while (_pendingUris.TryDequeue(out var uri))
        {
            try
            {
                var query = ParseQuery(uri.Query);
                _statusMessage = query.ContainsKey("todoConnected")
                    ? "Microsoft To Do is connected. Refreshing tasks..."
                    : query.TryGetValue("todoError", out var todoError) && !string.IsNullOrWhiteSpace(todoError)
                        ? ToErrorMessage(todoError)
                        : query.TryGetValue("error", out var error) && !string.IsNullOrWhiteSpace(error)
                            ? "Microsoft To Do connection was canceled or failed."
                            : "Returned from Microsoft To Do connection.";
                navigationService.NavigateTo(NavigationPageKeys.MicrosoftTodoPage);
            }
            catch (Exception ex)
            {
                logger.Error(ex, "Failed to process Microsoft To Do return.");
                _statusMessage = $"Microsoft To Do return could not be processed: {ex.Message}";
            }
        }

        return Task.CompletedTask;
    }

    public string? ConsumeStatusMessage()
    {
        var message = _statusMessage;
        _statusMessage = null;
        return message;
    }

    private bool IsMicrosoftTodoUri(Uri uri) =>
        uri.Scheme.Equals(clientEnvironment.ProtocolScheme, StringComparison.OrdinalIgnoreCase)
        && uri.Host.Equals("microsoft-todo", StringComparison.OrdinalIgnoreCase);

    private static string ToErrorMessage(string code) => code switch
    {
        "connection_conflict" => "This Microsoft To Do account is already connected to another Kanban account.",
        _ => "Microsoft To Do connection was canceled or failed."
    };

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var trimmed = query.TrimStart('?');
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return result;
        }

        foreach (var pair in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            var key = Uri.UnescapeDataString(parts[0].Replace('+', ' '));
            var value = parts.Length == 2 ? Uri.UnescapeDataString(parts[1].Replace('+', ' ')) : string.Empty;
            result[key] = value;
        }

        return result;
    }
}
