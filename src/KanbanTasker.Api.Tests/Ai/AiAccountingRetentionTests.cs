using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Api.Tests;

public sealed class AiAccountingRetentionTests
{
    [Fact]
    public async Task Sqlite_BoundsCleanupAndPreservesUnresolvedWork()
    {
        using var factory = new TestDbFactory();
        await VerifyAsync(factory);
    }

    private static async Task VerifyAsync(IDbContextFactory<KanbanDbContext> factory)
    {
        var now = DateTimeOffset.UtcNow;
        await using (var seed = factory.CreateDbContext())
        {
            seed.AiAccountingOperations.AddRange(
                Operation(1, "completed", now.AddDays(-31)),
                Operation(2, "released", now.AddDays(-31)),
                Operation(3, "completed", now.AddDays(-29)),
                Operation(4, "released", now.AddDays(-1)),
                Operation(5, "commit_pending", null),
                Operation(6, "reconciliation_required", null),
                Operation(7, "completed", now.AddDays(-31), version: 2),
                Operation(8, "completed", now.AddDays(-31), locked: true),
                Operation(9, "completed", null));
            await seed.SaveChangesAsync();
        }

        await using (var first = factory.CreateDbContext())
        {
            Assert.Equal(1, await AiAccountingRetention.CleanupAsync(first, 1, default));
            Assert.Equal(8, await first.AiAccountingOperations.CountAsync());
        }

        async Task<int> SweepAsync()
        {
            await using var db = factory.CreateDbContext();
            return await AiAccountingRetention.CleanupAsync(db, 100, default);
        }
        Assert.Equal(1, (await Task.WhenAll(SweepAsync(), SweepAsync())).Sum());
        Assert.Equal(0, await SweepAsync());

        await using var verification = factory.CreateDbContext();
        var remaining = await verification.AiAccountingOperations.OrderBy(item => item.ExchangeId).ToListAsync();
        Assert.Equal(7, remaining.Count);
        foreach (var row in remaining)
        {
            if (row.ExchangeId is 3 or 4)
            {
                Assert.Empty(row.ReservationRequestJson);
                Assert.Empty(row.ReservationJson);
                Assert.Empty(row.CommitRequestJson);
                Assert.Equal(0, row.RecoveryAttempts);
                Assert.NotNull(row.PayloadsClearedAt);
            }
            else
            {
                Assert.Equal("fixture-reserve", row.ReservationRequestJson);
                Assert.Equal("fixture-result", row.ReservationJson);
                Assert.Equal("fixture-commit", row.CommitRequestJson);
                Assert.Equal(2, row.RecoveryAttempts);
                Assert.Null(row.PayloadsClearedAt);
            }
        }
    }

    private static AiAccountingOperationEntity Operation(long exchangeId, string status,
        DateTimeOffset? completedAt, int version = 1, bool locked = false) => new()
    {
        ExchangeId = exchangeId,
        Status = status,
        WorkflowVersion = version,
        CreatedAt = DateTimeOffset.UtcNow.AddDays(-90),
        UpdatedAt = completedAt ?? DateTimeOffset.UtcNow,
        CompletedAt = completedAt,
        RecoveryAttempts = 2,
        ReservationRequestJson = "fixture-reserve",
        ReservationJson = "fixture-result",
        CommitRequestJson = "fixture-commit",
        AttemptToken = locked ? "v1:" + Guid.NewGuid().ToString("N") : string.Empty,
        LockedUntil = locked ? DateTimeOffset.UtcNow.AddMinutes(1) : null
    };
}
