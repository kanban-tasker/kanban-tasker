using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IAdminFeedbackTriageRepository
{
    Task<AdminFeedbackTriageDto> GetAsync(long id, CancellationToken ct);
    Task<AdminFeedbackTriageDto> UpdateAsync(long id, UpdateAdminFeedbackTriageDto request, CancellationToken ct);
    Task UpdateStatusAsync(long id, string status, CancellationToken ct);
}

public sealed class AdminTriageConflictException() : Exception(
    "This submission changed while you were editing. Reload its current triage before saving again.");
