using System.Net;

namespace KanbanTasker.Services.MicrosoftTodo;

public sealed class MicrosoftTodoGraphException : InvalidOperationException
{
    public MicrosoftTodoGraphException(HttpStatusCode statusCode, string responseBody)
        : base($"Microsoft To Do returned {(int)statusCode}.")
    {
        StatusCode = statusCode;
        ResponseBody = responseBody;
    }

    public HttpStatusCode StatusCode { get; }
    public string ResponseBody { get; }
}
