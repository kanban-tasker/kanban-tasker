using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Announcements;

public interface IAppAnnouncementService
{
    Task<IReadOnlyList<AppAnnouncementDto>> GetActiveAsync(CancellationToken cancellationToken = default);

    Task DismissAsync(long announcementId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AppAnnouncementAdminDto>> GetAdminListAsync(CancellationToken cancellationToken = default);

    Task<AppAnnouncementAdminDto> CreateAsync(
        CreateAppAnnouncementRequestDto request,
        CancellationToken cancellationToken = default);

    Task<AppAnnouncementAdminDto> UpdateAsync(
        long announcementId,
        UpdateAppAnnouncementRequestDto request,
        CancellationToken cancellationToken = default);

    Task<AppAnnouncementAdminDto> ArchiveAsync(long announcementId, CancellationToken cancellationToken = default);
}
