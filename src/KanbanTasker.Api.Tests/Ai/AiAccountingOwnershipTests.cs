using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Api.Tests;

public sealed class AiAccountingOwnershipTests
{
    [Fact]
    public async Task Sqlite_AttemptsFenceExpiredOutcomesAndBoundRecovery()
    {
        using var factory = new TestDbFactory();
        await VerifyAsync(factory);
    }

    private static async Task VerifyAsync(IDbContextFactory<KanbanDbContext> factory)
    {
        long id;
        await using (var seed = factory.CreateDbContext())
        {
            var conversation = new AiConversationEntity
            {
                Title = "AI ownership fixture",
                Workspace = new WorkspaceEntity { Name = "AI fixture", Slug = "ai-fixture" },
                UserProfile = new UserProfileEntity { Provider = "test", SubjectId = Guid.NewGuid().ToString("N") }
            };
            seed.AiConversations.Add(conversation);
            await seed.SaveChangesAsync();
            var operation = new AiAccountingOperationEntity
            {
                ConversationId = conversation.Id,
                UserProfileId = conversation.UserProfileId!.Value,
                WorkspaceId = conversation.WorkspaceId,
                ExchangeId = 1,
                CreatedAt = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(seed, default))
            };
            seed.AiAccountingOperations.Add(operation);
            await seed.SaveChangesAsync();
            id = operation.Id;

            seed.AiConversations.Remove(conversation);
            await seed.SaveChangesAsync();
            Assert.Empty(await seed.AiConversations.ToListAsync());
            Assert.Single(await seed.AiAccountingOperations.ToListAsync());
        }

        await using var first = factory.CreateDbContext();
        await using var second = factory.CreateDbContext();
        var tokenA = NewToken();
        var tokenB = NewToken();
        var claims = await Task.WhenAll(AiAccountingOwnership.ClaimAsync(first, id, tokenA, default),
            AiAccountingOwnership.ClaimAsync(second, id, tokenB, default));
        Assert.Equal(1, claims.Sum());
        var owner = claims[0] == 1 ? tokenA : tokenB;
        Assert.Equal(1, await AiAccountingOwnership.RenewAsync(first, id, owner, default));
        Assert.Empty(await AiAccountingOwnership.Due(first).ToListAsync());
        await ExpireAsync(first, id);
        Assert.Equal(0, await AiAccountingOwnership.RenewAsync(first, id, owner, default));
        Assert.Equal(0, await AiAccountingOwnership.DeferAsync(first, id, owner, 30, "late_failure", default));
        await using (var transaction = await first.Database.BeginTransactionAsync())
        {
            Assert.Equal(0, await AiAccountingOwnership.LockAsync(first, id, owner, default));
        }

        var replacement = NewToken();
        Assert.Equal(1, await AiAccountingOwnership.ClaimAsync(second, id, replacement, default));
        Assert.Equal(0, await AiAccountingOwnership.DeferAsync(first, id, owner, 30, "late_failure", default));
        await using (var transaction = await second.Database.BeginTransactionAsync())
        {
            Assert.Equal(1, await AiAccountingOwnership.LockAsync(second, id, replacement, default));
            var row = await second.AiAccountingOperations.SingleAsync(item => item.Id == id);
            row.Status = "provider_in_progress";
            await second.SaveChangesAsync();
            // Abandonment rolls the staged phase back, including the ownership lock write.
        }
        second.ChangeTracker.Clear();
        Assert.Equal("reservation_pending", await first.AiAccountingOperations.Select(item => item.Status).SingleAsync());
        Assert.Equal(1, await AiAccountingOwnership.DeferAsync(second, id, replacement, 30, "temporary", default));
        Assert.Empty(await AiAccountingOwnership.Due(first).ToListAsync());
        Assert.Equal(0, await AiAccountingOwnership.ClaimAsync(first, id, NewToken(), default));

        await first.AiAccountingOperations.Where(item => item.Id == id).ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.NextAttemptAt, DateTimeOffset.UnixEpoch)
            .SetProperty(item => item.RecoveryAttempts, 7));
        var finalOwner = NewToken();
        Assert.Equal(1, await AiAccountingOwnership.ClaimAsync(second, id, finalOwner, default));
        Assert.Equal(0, await AiAccountingOwnership.ExhaustAsync(first, id, default));
        await ExpireAsync(first, id);
        Assert.Single(await AiAccountingOwnership.Exhaustible(first).ToListAsync());
        Assert.Equal(1, await AiAccountingOwnership.ExhaustAsync(first, id, default));
        Assert.Equal(0, await AiAccountingOwnership.ClaimAsync(second, id, NewToken(), default));
        Assert.Equal("reconciliation_required", await first.AiAccountingOperations.Select(item => item.Status).SingleAsync());
    }

    private static Task<int> ExpireAsync(KanbanDbContext db, long id) =>
        db.AiAccountingOperations.Where(item => item.Id == id).ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.LockedUntil, DateTimeOffset.UtcNow.AddMinutes(-1)));

    private static string NewToken() => "v1:" + Guid.NewGuid().ToString("N");
}
