using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Configuration;

internal static class ListItemTagProjectionModel
{
    internal static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ListItemTagMembershipEntity>(entity =>
        {
            entity.ToTable("ListItemTagMemberships");
            entity.HasKey(row => new { row.ItemId, row.Ordinal });
            entity.Property(row => row.Value).HasMaxLength(2000).IsRequired();
            entity.Property(row => row.NormalizedValue).HasMaxLength(2000).IsRequired();
            entity.Property(row => row.KeyHash).HasMaxLength(64).IsRequired();
            entity.Property(row => row.SortPrefix).HasMaxLength(128).IsRequired();
            entity.HasIndex(row => new { row.ListId, row.KeyHash, row.ItemId });
            entity.HasIndex(row => new { row.ListId, row.SortPrefix, row.ItemId });
            // A second cascade from Lists would create a SQL Server multiple-path
            // cascade. The source item is the single deletion owner.
            entity.HasOne<TaskListItemEntity>().WithMany().HasForeignKey(row => row.ItemId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ListItemTagProjectionStateEntity>(entity =>
        {
            entity.ToTable("ListItemTagProjectionStates");
            entity.HasKey(row => row.ListId);
            entity.Property(row => row.Status).HasMaxLength(24).IsRequired();
            entity.Property(row => row.FailureCode).HasMaxLength(80).IsRequired();
            entity.HasIndex(row => new { row.Status, row.NextAttemptAt, row.LastProcessedAt, row.ListId });
            entity.HasOne<TaskListEntity>().WithMany().HasForeignKey(row => row.ListId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
