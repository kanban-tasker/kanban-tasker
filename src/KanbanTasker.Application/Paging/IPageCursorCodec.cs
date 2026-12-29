using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Application.Paging;

public sealed record PageCursorState(string Binding, string Version, PagePosition Position);

public interface IPageCursorCodec
{
    string Protect(PageCursorState state);

    PageCursorState Unprotect(string cursor);
}
