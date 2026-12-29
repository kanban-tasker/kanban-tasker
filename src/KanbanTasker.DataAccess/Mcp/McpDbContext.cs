using Microsoft.EntityFrameworkCore;
using OpenIddict.EntityFrameworkCore.Models;

namespace KanbanTasker.DataAccess.Mcp;

/// <summary>Optional PostgreSQL module state, never part of ordinary Kanban startup readiness.</summary>
public sealed class McpDbContext(DbContextOptions<McpDbContext> options) : DbContext(options)
{
    public const string Schema = "mcp";
    public const string MigrationHistoryTable = "__McpMigrationsHistory";

    public DbSet<McpGrantEntity> Grants => Set<McpGrantEntity>();
    public DbSet<McpGrantWorkspaceEntity> GrantWorkspaces => Set<McpGrantWorkspaceEntity>();
    public DbSet<McpOperationReceiptEntity> OperationReceipts => Set<McpOperationReceiptEntity>();
    public DbSet<McpTaskRevisionEntity> TaskRevisions => Set<McpTaskRevisionEntity>();
    public DbSet<McpStorageBudgetEntity> StorageBudgets => Set<McpStorageBudgetEntity>();
    public DbSet<McpRuntimeControlEntity> RuntimeControl => Set<McpRuntimeControlEntity>();
    public DbSet<McpAuthorizationTransactionEntity> AuthorizationTransactions => Set<McpAuthorizationTransactionEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.UseOpenIddict();

        // Reviewed metadata URLs use the same bounded identity in framework and grant storage.
        modelBuilder.Entity<OpenIddictEntityFrameworkCoreApplication>()
            .Property(item => item.ClientId).HasMaxLength(400);

        ConfigureGrants(modelBuilder);
        ConfigureReceipts(modelBuilder);

        modelBuilder.Entity<McpRuntimeControlEntity>(entity =>
        {
            entity.ToTable("RuntimeControl", table =>
            {
                table.HasCheckConstraint("CK_McpRuntimeControl_Singleton", "\"Id\" = 1");
                table.HasCheckConstraint("CK_McpRuntimeControl_Writes", "\"Enabled\" OR NOT \"WritesEnabled\"");
                table.HasCheckConstraint("CK_McpRuntimeControl_Revision", "\"Revision\" > 0");
            });
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Id).ValueGeneratedNever();
        });

        modelBuilder.Entity<McpStorageBudgetEntity>(entity =>
        {
            entity.ToTable("StorageBudgets", table =>
            {
                table.HasCheckConstraint("CK_McpStorageBudget_Used", "\"Used\" >= 0");
                table.HasCheckConstraint("CK_McpStorageBudget_Maximum", "\"Maximum\" >= 0");
            });
            entity.HasKey(item => item.Name);
            entity.Property(item => item.Name).HasMaxLength(32);
        });

        modelBuilder.Entity<McpAuthorizationTransactionEntity>(entity =>
        {
            entity.ToTable("AuthorizationTransactions");
            entity.HasKey(item => item.HandleHash);
            entity.Property(item => item.HandleHash).HasMaxLength(64);
            entity.Property(item => item.BrowserBindingHash).HasMaxLength(64);
            entity.Property(item => item.SessionBindingHash).HasMaxLength(64);
            entity.Property(item => item.ProtectedRequest).HasMaxLength(16384);
            entity.HasIndex(item => item.ExpiresAt);
            entity.HasIndex(item => item.UserProfileId);
        });

        modelBuilder.Entity<McpTaskRevisionEntity>(entity =>
        {
            entity.ToTable("TaskRevisions");
            entity.HasKey(item => item.TaskId);
            entity.Property(item => item.TaskId).ValueGeneratedNever();
            entity.Property(item => item.Version).ValueGeneratedNever();
        });
    }

    private static void ConfigureGrants(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<McpGrantEntity>(entity =>
        {
            entity.ToTable("Grants");
            entity.HasKey(item => item.AuthorizationId);
            entity.Property(item => item.AuthorizationId).HasMaxLength(100);
            entity.Property(item => item.ClientId).HasMaxLength(400);
            entity.Property(item => item.Resource).HasMaxLength(500);
            entity.HasIndex(item => new { item.UserProfileId, item.RevokedAt });
            entity.HasIndex(item => item.AbsoluteExpiresAt);
            entity.HasOne<OpenIddictEntityFrameworkCoreAuthorization>()
                .WithMany()
                .HasForeignKey(item => item.AuthorizationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<McpGrantWorkspaceEntity>(entity =>
        {
            entity.ToTable("GrantWorkspaces");
            entity.HasKey(item => new { item.AuthorizationId, item.WorkspaceId });
            entity.Property(item => item.AuthorizationId).HasMaxLength(100);
            entity.HasOne(item => item.Grant)
                .WithMany(item => item.Workspaces)
                .HasForeignKey(item => item.AuthorizationId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureReceipts(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<McpOperationReceiptEntity>(entity =>
        {
            entity.ToTable("OperationReceipts");
            entity.HasKey(item => new
            {
                item.UserProfileId,
                item.AuthorizationId,
                item.WorkspaceId,
                item.Operation,
                item.OperationKey
            });
            entity.Property(item => item.AuthorizationId).HasMaxLength(100);
            entity.Property(item => item.Operation).HasMaxLength(40);
            entity.Property(item => item.OperationKey).HasMaxLength(128);
            entity.Property(item => item.RequestHash).HasMaxLength(32);
            entity.HasIndex(item => item.MarkerExpiresAt);
            entity.HasIndex(item => item.ResultExpiresAt);

            // Receipts must outlive authorization pruning and task deletion while their
            // operation keys remain unsafe to reuse. They contain no task text or tokens.
        });
    }
}
