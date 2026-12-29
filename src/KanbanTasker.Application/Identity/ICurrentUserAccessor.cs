namespace KanbanTasker.Application.Identity;

public interface ICurrentUserAccessor
{
    CurrentUser GetCurrentUser();
}
