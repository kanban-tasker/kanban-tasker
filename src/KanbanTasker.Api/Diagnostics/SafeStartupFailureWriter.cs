using System.Text.Json;

namespace KanbanTasker.Api.Diagnostics;

public static class SafeStartupFailureWriter
{
    public static void Write(Exception exception)
    {
        var payload = JsonSerializer.Serialize(new
        {
            timestamp = DateTimeOffset.UtcNow,
            level = "fatal",
            eventName = "api_startup_failed",
            errorType = exception.GetType().Name
        });
        Console.Error.WriteLine(payload);
    }
}

