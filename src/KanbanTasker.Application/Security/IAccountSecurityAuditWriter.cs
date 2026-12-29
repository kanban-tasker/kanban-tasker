using KanbanTasker.DataAccess;

namespace KanbanTasker.Application.Security;

public interface IAccountSecurityAuditWriter
{
    void Add(KanbanDbContext db, AccountSecurityAuditEvent auditEvent);

    Task RecordAsync(AccountSecurityAuditEvent auditEvent, CancellationToken cancellationToken = default);
}
