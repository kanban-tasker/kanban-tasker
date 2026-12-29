namespace KanbanTasker.Api.MicrosoftTodo;

public sealed class MicrosoftTodoConnectionBusyException : InvalidOperationException
{
    public MicrosoftTodoConnectionBusyException()
        : base("Microsoft To Do connection is updating. Please try again shortly.")
    {
    }
}

public class MicrosoftTodoConnectionRequiredException : InvalidOperationException
{
    public MicrosoftTodoConnectionRequiredException(string message = "Connect Microsoft To Do to import tasks.")
        : base(message)
    {
    }
}

public sealed class MicrosoftTodoConnectionConflictException : InvalidOperationException
{
    public MicrosoftTodoConnectionConflictException(string message)
        : base(message)
    {
    }
}
