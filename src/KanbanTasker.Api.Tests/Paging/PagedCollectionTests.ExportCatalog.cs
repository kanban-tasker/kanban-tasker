using KanbanTasker.Api.Paging;
using KanbanTasker.Application.Paging;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.DataAccess.Repositories.Ef;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Api.Tests;

public sealed class PagedCollectionTests
{
    [Fact]
    public async Task ExportCatalog_OnlyReturnsOwnedWorkspacesAndRejectsOrdinaryCursors()
    {
        using var factory = new TestDbFactory();
        await using var db = factory.CreateDbContext();
        foreach (var command in CollectionRevisionTriggersV1.Create(db.Database.ProviderName!))
        {
            await db.Database.ExecuteSqlRawAsync(command);
        }

        var user = new UserProfileEntity { Provider = "test", SubjectId = "export-reader", DisplayName = "Owner" };
        foreach (var name in new[] { "Active", "Archived", "Shared" })
        {
            db.WorkspaceMembers.Add(new WorkspaceMemberEntity
            {
                UserProfile = user,
                Role = name == "Shared" ? "Member" : "Owner",
                Workspace = new WorkspaceEntity
                {
                    Name = name,
                    Slug = name.ToLowerInvariant(),
                    ArchivedAt = name == "Archived" ? DateTimeOffset.UtcNow : null
                }
            });
        }
        await db.SaveChangesAsync();

        var service = new PagedCollectionService(new EfPagedCollectionRepository(factory),
            new DataProtectionPageCursorCodec(new EphemeralDataProtectionProvider()));
        var owned = await service.GetWorkspacesAsync(user.Id, new(), true, default, ownerOnly: true);
        Assert.Equal(new[] { "Active", "Archived" }, owned.Items.Select(item => item.Name).Order().ToArray());
        var active = await service.GetWorkspacesAsync(user.Id, new(), false, default, ownerOnly: true);
        Assert.Equal("Active", Assert.Single(active.Items).Name);

        var ordinary = await service.GetWorkspacesAsync(user.Id, new() { PageSize = 1 }, true, default);
        Assert.NotNull(ordinary.NextCursor);
        var error = await Assert.ThrowsAsync<CollectionPageException>(() => service.GetWorkspacesAsync(
            user.Id, new() { PageSize = 1, Cursor = ordinary.NextCursor }, true, default, ownerOnly: true));
        Assert.Equal("paging_cursor_invalid", error.Code);
    }
}
