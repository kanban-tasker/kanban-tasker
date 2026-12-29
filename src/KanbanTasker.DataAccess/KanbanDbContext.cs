using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess;

public sealed class KanbanDbContext : DbContext
{
    public KanbanDbContext(DbContextOptions<KanbanDbContext> options) : base(options)
    {
        if (Database.IsSqlite() && Database.GetDbConnection() is SqliteConnection sqlite)
        {
            sqlite.CreateFunction<string?, long?>("kanban_utc_ticks", value =>
                value is null ? null : DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture).UtcTicks,
                isDeterministic: true);
            sqlite.CreateFunction<string?, string?, string?, string, long?>("kanban_task_due_sort_ticks", TaskDueSortFunctions.SqliteSortTicks);
            sqlite.CreateFunction<string?, string?, string?, string, int?>("kanban_task_calendar_day", TaskCalendarFunctions.SqliteDayKey);
            sqlite.CreateFunction<string?, string?>("kanban_paging_casefold_v1", value => value?.ToUpperInvariant(), isDeterministic: true);
        }
    }

    private const int SqliteLockedRetryCount = 4;
    private const int SqliteLockedRetryDelayMilliseconds = 75;
    private static readonly SemaphoreSlim SqliteSaveChangesGate = new(1, 1);

    public DbSet<AdminAuditEventEntity> AdminAuditEvents => Set<AdminAuditEventEntity>();
    public DbSet<CollectionRevisionEntity> CollectionRevisions => Set<CollectionRevisionEntity>();
    public DbSet<ScheduleProjectionEntity> ScheduleProjections => Set<ScheduleProjectionEntity>();
    public DbSet<ScheduleProjectionOccurrenceEntity> ScheduleProjectionOccurrences => Set<ScheduleProjectionOccurrenceEntity>();
    public DbSet<ScheduleProjectionBudgetEntity> ScheduleProjectionBudgets => Set<ScheduleProjectionBudgetEntity>();
    public DbSet<ScheduleProjectionFacetEntity> ScheduleProjectionFacets => Set<ScheduleProjectionFacetEntity>();
    public DbSet<UserProfileEntity> UserProfiles => Set<UserProfileEntity>();
    public DbSet<DeletedUserProfileEntity> DeletedUserProfiles => Set<DeletedUserProfileEntity>();
    public DbSet<DeletedUserProfileWarningEntity> DeletedUserProfileWarnings => Set<DeletedUserProfileWarningEntity>();
    public DbSet<UserIdentityEntity> UserIdentities => Set<UserIdentityEntity>();
    public DbSet<UserSessionEntity> UserSessions => Set<UserSessionEntity>();
    public DbSet<AuthStateEntity> AuthStates => Set<AuthStateEntity>();
    public DbSet<AuthLoginCodeEntity> AuthLoginCodes => Set<AuthLoginCodeEntity>();
    public DbSet<AppleDeletionReauthorizationGrantEntity> AppleDeletionReauthorizationGrants => Set<AppleDeletionReauthorizationGrantEntity>();
    public DbSet<IdentityReauthorizationGrantEntity> IdentityReauthorizationGrants => Set<IdentityReauthorizationGrantEntity>();
    public DbSet<AccountSecurityEventEntity> AccountSecurityEvents => Set<AccountSecurityEventEntity>();
    public DbSet<UserFeedbackEntity> UserFeedback => Set<UserFeedbackEntity>();
    public DbSet<UserFeedbackAttachmentEntity> UserFeedbackAttachments => Set<UserFeedbackAttachmentEntity>();
    public DbSet<TransactionalEmailOutboxMessageEntity> TransactionalEmailOutboxMessages => Set<TransactionalEmailOutboxMessageEntity>();
    public DbSet<BillingProductEventInboxEntity> BillingProductEventInboxMessages => Set<BillingProductEventInboxEntity>();
    public DbSet<BillingCacheGenerationEntity> BillingCacheGenerations => Set<BillingCacheGenerationEntity>();
    public DbSet<BillingCacheMutationEntity> BillingCacheMutations => Set<BillingCacheMutationEntity>();
    public DbSet<MicrosoftTodoConnectionEntity> MicrosoftTodoConnections => Set<MicrosoftTodoConnectionEntity>();
    public DbSet<MicrosoftTodoConnectionStateEntity> MicrosoftTodoConnectionStates => Set<MicrosoftTodoConnectionStateEntity>();
    public DbSet<WorkspaceEntity> Workspaces => Set<WorkspaceEntity>();
    public DbSet<WorkspaceImportReceiptEntity> WorkspaceImportReceipts => Set<WorkspaceImportReceiptEntity>();
    public DbSet<ListItemConversionReceiptEntity> ListItemConversionReceipts => Set<ListItemConversionReceiptEntity>();
    public DbSet<DeletedWorkspaceEntity> DeletedWorkspaces => Set<DeletedWorkspaceEntity>();
    public DbSet<WorkspaceExportJobEntity> WorkspaceExportJobs => Set<WorkspaceExportJobEntity>();
    public DbSet<WorkspaceExportArtifactEntity> WorkspaceExportArtifacts => Set<WorkspaceExportArtifactEntity>();
    public DbSet<LocalFileDeletionJobEntity> LocalFileDeletionJobs => Set<LocalFileDeletionJobEntity>();
    public DbSet<WorkspaceMemberEntity> WorkspaceMembers => Set<WorkspaceMemberEntity>();
    public DbSet<BoardEntity> Boards => Set<BoardEntity>();
    public DbSet<TaskListEntity> Lists => Set<TaskListEntity>();
    public DbSet<TaskListItemEntity> ListItems => Set<TaskListItemEntity>();
    public DbSet<ListItemTagMembershipEntity> ListItemTagMemberships => Set<ListItemTagMembershipEntity>();
    public DbSet<ListItemTagProjectionStateEntity> ListItemTagProjectionStates => Set<ListItemTagProjectionStateEntity>();
    public DbSet<TaskEntity> Tasks => Set<TaskEntity>();
    public DbSet<ColumnEntity> Columns => Set<ColumnEntity>();
    public DbSet<TaskAttachmentEntity> Attachments => Set<TaskAttachmentEntity>();
    public DbSet<AttachmentBlobDeletionJobEntity> AttachmentBlobDeletionJobs => Set<AttachmentBlobDeletionJobEntity>();
    public DbSet<TaskStepEntity> Steps => Set<TaskStepEntity>();
    public DbSet<TaskActivityEntryEntity> TaskActivityEntries => Set<TaskActivityEntryEntity>();
    public DbSet<TaskNoteVersionEntity> NoteVersions => Set<TaskNoteVersionEntity>();
    public DbSet<TaskDependencyEntity> Dependencies => Set<TaskDependencyEntity>();
    public DbSet<TaskTagEntity> Tags => Set<TaskTagEntity>();
    public DbSet<TagCatalogStateEntity> TagCatalogStates => Set<TagCatalogStateEntity>();
    public DbSet<TaskNotificationEntity> Notifications => Set<TaskNotificationEntity>();
    public DbSet<TaskReminderJobEntity> TaskReminderJobs => Set<TaskReminderJobEntity>();
    public DbSet<NotificationPushEndpointEntity> NotificationPushEndpoints => Set<NotificationPushEndpointEntity>();
    public DbSet<NotificationPreferenceEntity> NotificationPreferences => Set<NotificationPreferenceEntity>();
    public DbSet<NotificationDeliveryAttemptEntity> NotificationDeliveryAttempts => Set<NotificationDeliveryAttemptEntity>();
    public DbSet<AiConversationEntity> AiConversations => Set<AiConversationEntity>();
    public DbSet<AiConversationMessageEntity> AiConversationMessages => Set<AiConversationMessageEntity>();
    public DbSet<AiConversationActionEntity> AiConversationActions => Set<AiConversationActionEntity>();
    public DbSet<AiConversationExchangeEntity> AiConversationExchanges => Set<AiConversationExchangeEntity>();
    public DbSet<AiAccountingOperationEntity> AiAccountingOperations => Set<AiAccountingOperationEntity>();
    public DbSet<AiDirectChatOperationEntity> AiDirectChatOperations => Set<AiDirectChatOperationEntity>();
    public DbSet<AccountDeletionOperationEntity> AccountDeletionOperations => Set<AccountDeletionOperationEntity>();
    public DbSet<AppAnnouncementEntity> AppAnnouncements => Set<AppAnnouncementEntity>();
    public DbSet<AppAnnouncementDismissalEntity> AppAnnouncementDismissals => Set<AppAnnouncementDismissalEntity>();
    public DbSet<MicrosoftTodoListCacheEntity> MicrosoftTodoLists => Set<MicrosoftTodoListCacheEntity>();
    public DbSet<MicrosoftTodoTaskCacheEntity> MicrosoftTodoTasks => Set<MicrosoftTodoTaskCacheEntity>();

    public override int SaveChanges() => SaveChanges(acceptAllChangesOnSuccess: true);

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        NormalizeDateTimeOffsetsForStorage();

        if (Database.IsSqlServer() && SqlServerDeleteReferences.RequiresPreparation(this))
        {
            using var transaction = Database.CurrentTransaction is null ? Database.BeginTransaction() : null;
            SqlServerDeleteReferences.Prepare(this);
            var result = base.SaveChanges(acceptAllChangesOnSuccess);
            transaction?.Commit();
            return result;
        }

        // An explicit SQLite transaction already owns the database write lock.
        // Waiting for a competing implicit writer's process gate inverts lock order.
        if (!IsSqliteProvider() || Database.CurrentTransaction is not null)
        {
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }

        SqliteSaveChangesGate.Wait();
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    return base.SaveChanges(acceptAllChangesOnSuccess);
                }
                catch (Exception ex) when (IsRetryableSqliteLock(ex) && attempt < SqliteLockedRetryCount)
                {
                    Thread.Sleep(SqliteLockedRetryDelayMilliseconds * (attempt + 1));
                }
            }
        }
        finally
        {
            SqliteSaveChangesGate.Release();
        }
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        SaveChangesAsync(acceptAllChangesOnSuccess: true, cancellationToken);

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        NormalizeDateTimeOffsetsForStorage();

        if (Database.IsSqlServer() && SqlServerDeleteReferences.RequiresPreparation(this))
        {
            await using var transaction = Database.CurrentTransaction is null
                ? await Database.BeginTransactionAsync(cancellationToken)
                : null;
            await SqlServerDeleteReferences.PrepareAsync(this, cancellationToken);
            var result = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            return result;
        }

        // Keep the same lock ordering as synchronous SaveChanges above.
        if (!IsSqliteProvider() || Database.CurrentTransaction is not null)
        {
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        await SqliteSaveChangesGate.WaitAsync(cancellationToken);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
                }
                catch (Exception ex) when (IsRetryableSqliteLock(ex) && attempt < SqliteLockedRetryCount)
                {
                    await Task.Delay(SqliteLockedRetryDelayMilliseconds * (attempt + 1), cancellationToken);
                }
            }
        }
        finally
        {
            SqliteSaveChangesGate.Release();
        }
    }

    private bool IsSqliteProvider() =>
        Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true;

    private bool RequiresUtcDateTimeOffsetStorage() =>
        Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true ||
        Database.ProviderName?.Contains("PostgreSQL", StringComparison.OrdinalIgnoreCase) == true;

    private void NormalizeDateTimeOffsetsForStorage()
    {
        if (!RequiresUtcDateTimeOffsetStorage())
        {
            return;
        }

        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
            {
                continue;
            }

            foreach (var property in entry.Properties)
            {
                var clrType = property.Metadata.ClrType;
                if (clrType != typeof(DateTimeOffset) && clrType != typeof(DateTimeOffset?))
                {
                    continue;
                }

                if (property.CurrentValue is DateTimeOffset value && value.Offset != TimeSpan.Zero)
                {
                    property.CurrentValue = value.ToUniversalTime();
                }
            }
        }
    }

    private static bool IsRetryableSqliteLock(Exception exception)
    {
        if (exception is SqliteException { SqliteErrorCode: 5 or 6 })
        {
            return true;
        }

        return exception.InnerException != null && IsRetryableSqliteLock(exception.InnerException);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        Configuration.ListItemTagProjectionModel.Configure(modelBuilder);
        modelBuilder.HasDbFunction(typeof(PagingTextFunctions).GetMethod(nameof(PagingTextFunctions.Fold))!)
            .HasName(IsSqliteProvider() ? "kanban_paging_casefold_v1" : "UPPER")
            .IsBuiltIn();

        if (IsSqliteProvider())
        {
            modelBuilder.HasDbFunction(typeof(SqliteDateFunctions).GetMethod(nameof(SqliteDateFunctions.UtcTicks))!)
                .HasName("kanban_utc_ticks")
                .IsBuiltIn();
        }

        var taskDueFunction = modelBuilder.HasDbFunction(typeof(TaskDueSortFunctions).GetMethod(nameof(TaskDueSortFunctions.SortTicks))!)
            .HasName("kanban_task_due_sort_ticks");
        if (Database.IsSqlServer()) taskDueFunction.HasSchema("dbo");

        var calendarDayFunction = modelBuilder.HasDbFunction(typeof(TaskCalendarFunctions).GetMethod(nameof(TaskCalendarFunctions.DayKey))!)
            .HasName("kanban_task_calendar_day");
        if (Database.IsSqlServer()) calendarDayFunction.HasSchema("dbo");

        modelBuilder.Entity<CollectionRevisionEntity>(entity =>
        {
            entity.ToTable("CollectionRevisions");
            entity.HasKey(revision => revision.Scope);
            entity.Property(revision => revision.Scope).HasMaxLength(64);
        });

        modelBuilder.Entity<ScheduleProjectionEntity>(entity =>
        {
            entity.ToTable("ScheduleProjections");
            entity.HasKey(projection => projection.Id);
            entity.Property(projection => projection.RequestKey).HasMaxLength(64).IsRequired();
            entity.Property(projection => projection.SourceVersion).HasMaxLength(128).IsRequired();
            entity.Property(projection => projection.QueryJson).HasMaxLength(8000).IsRequired();
            entity.Property(projection => projection.Status).HasMaxLength(24).IsRequired();
            entity.Property(projection => projection.LockedBy).HasMaxLength(64).IsRequired();
            entity.Property(projection => projection.ErrorCode).HasMaxLength(100).IsRequired();
            entity.HasIndex(projection => new { projection.UserProfileId, projection.RequestKey }).IsUnique();
            entity.HasIndex(projection => new { projection.Status, projection.LockedUntil, projection.CreatedAt });
            entity.HasIndex(projection => projection.ExpiresAt);
            entity.HasOne<UserProfileEntity>().WithMany().HasForeignKey(projection => projection.UserProfileId).OnDelete(DeleteBehavior.Cascade);
            if (Database.IsSqlServer()) entity.ToTable("ScheduleProjections", mapping => mapping.UseSqlOutputClause(false));
        });

        modelBuilder.Entity<ScheduleProjectionOccurrenceEntity>(entity =>
        {
            entity.ToTable("ScheduleProjectionOccurrences");
            entity.HasKey(occurrence => new { occurrence.ProjectionId, occurrence.Ordinal });
            entity.Property(occurrence => occurrence.WorkspaceName).HasMaxLength(160).IsRequired();
            entity.Property(occurrence => occurrence.BoardName).HasMaxLength(160).IsRequired();
            entity.Property(occurrence => occurrence.Title).HasMaxLength(240).IsRequired();
            entity.Property(occurrence => occurrence.PayloadJson).HasMaxLength(16000).IsRequired();
            entity.HasIndex(occurrence => new
            {
                occurrence.ProjectionId,
                occurrence.StartsAtTicks,
                occurrence.PriorityRank,
                occurrence.WorkspaceName,
                occurrence.BoardName,
                occurrence.Title,
                occurrence.Ordinal
            }).HasDatabaseName("IX_ScheduleProjectionOccurrences_Page");
            entity.HasIndex(occurrence => new { occurrence.ProjectionId, occurrence.EndsAtTicks, occurrence.StartsAtTicks })
                .HasDatabaseName("IX_ScheduleProjectionOccurrences_Overlap");
            entity.HasOne<ScheduleProjectionEntity>().WithMany().HasForeignKey(occurrence => occurrence.ProjectionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ScheduleProjectionFacetEntity>(entity =>
        {
            entity.ToTable("ScheduleProjectionFacets");
            entity.HasKey(facet => new { facet.ProjectionId, facet.Ordinal });
            entity.Property(facet => facet.Kind).HasMaxLength(16).IsRequired();
            entity.Property(facet => facet.KeyHash).HasMaxLength(64).IsRequired();
            entity.Property(facet => facet.Value).HasMaxLength(2000).IsRequired();
            entity.Property(facet => facet.NormalizedValue).HasMaxLength(2000).IsRequired();
            entity.HasIndex(facet => new { facet.ProjectionId, facet.Kind, facet.KeyHash }).IsUnique();
            entity.HasOne<ScheduleProjectionEntity>().WithMany().HasForeignKey(facet => facet.ProjectionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ScheduleProjectionBudgetEntity>(entity =>
        {
            entity.ToTable("ScheduleProjectionBudgets");
            entity.HasKey(budget => budget.Name);
            entity.Property(budget => budget.Name).HasMaxLength(32);
            entity.HasData(new ScheduleProjectionBudgetEntity { Name = "calendar" });
        });

        modelBuilder.Entity<RuntimeOwnershipEntity>(entity =>
        {
            entity.ToTable("RuntimeOwnership");
            entity.HasKey(ownership => ownership.Name);
            entity.Property(ownership => ownership.Name).HasMaxLength(32);
            entity.HasData(new RuntimeOwnershipEntity
            {
                Name = "single",
                OwnerToken = Guid.Empty,
                LeaseExpiresAt = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            });
        });

        modelBuilder.Entity<RuntimeTopologyEntity>(entity =>
        {
            entity.ToTable("RuntimeTopology");
            entity.HasKey(row => row.Name);
            entity.Property(row => row.Name).HasMaxLength(32);
            entity.Property(row => row.Mode).HasMaxLength(16);
            entity.Property(row => row.Deployment).HasMaxLength(64);
            entity.Property(row => row.ConfigurationHash).HasMaxLength(64);
            entity.HasData(new RuntimeTopologyEntity());
        });

        modelBuilder.Entity<RuntimeMembershipEntity>(entity =>
        {
            entity.ToTable("RuntimeMemberships");
            entity.HasKey(row => row.ProcessId);
            entity.HasIndex(row => row.LeaseExpiresAt);
            entity.HasIndex(row => new { row.Epoch, row.LeaseExpiresAt });
        });

        modelBuilder.Entity<RuntimeCompatibilityEntity>(entity =>
        {
            entity.ToTable("RuntimeCompatibility");
            entity.HasKey(compatibility => compatibility.Name);
            entity.Property(compatibility => compatibility.Name).HasMaxLength(32);
            entity.HasData(new RuntimeCompatibilityEntity());
        });

        modelBuilder.Entity<WorkerScheduleEntity>(entity =>
        {
            entity.ToTable("WorkerSchedules");
            entity.HasKey(schedule => schedule.Name);
            entity.Property(schedule => schedule.Name).HasMaxLength(64);
            entity.Property(schedule => schedule.Status).HasMaxLength(16);
            var initial = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            entity.HasData(new[]
            {
                "AttachmentUploads", "FeedbackScreenshots", "FeedbackSupportEmails",
                "WorkspaceRetention", "CalendarProjectionRetention"
            }.Select(name => new WorkerScheduleEntity { Name = name, NextRunAt = initial, LeaseExpiresAt = initial }));
        });

        modelBuilder.Entity<WorkspaceImportReceiptEntity>(entity =>
        {
            entity.ToTable("WorkspaceImportReceipts");
            entity.HasKey(receipt => new { receipt.UserProfileId, receipt.OperationId });
            entity.HasIndex(receipt => receipt.WorkspaceId);
            entity.Property(receipt => receipt.RequestHash).HasMaxLength(64).IsRequired();
            entity.Property(receipt => receipt.ResultJson).IsRequired();
            entity.HasOne<UserProfileEntity>().WithMany().HasForeignKey(receipt => receipt.UserProfileId).OnDelete(DeleteBehavior.Cascade);
            // No workspace FK: deleting imported content must never erase replay protection.
        });

        modelBuilder.Entity<ListItemConversionReceiptEntity>(entity =>
        {
            entity.ToTable("ListItemConversionReceipts");
            entity.HasKey(receipt => new { receipt.UserProfileId, receipt.OperationId });
            entity.HasIndex(receipt => receipt.ExpiresAt);
            entity.Property(receipt => receipt.RequestHash).HasMaxLength(64).IsRequired();
            entity.HasOne<UserProfileEntity>().WithMany().HasForeignKey(receipt => receipt.UserProfileId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<TaskEntity>().WithMany().HasForeignKey(receipt => receipt.LiveTaskId)
                .OnDelete(DeleteBehavior.SetNull);
            // Content deletion must not erase evidence and permit an uncertain write to run again.
        });

        modelBuilder.Entity<BoardEntity>(entity =>
        {
            entity.ToTable("Boards");
            entity.HasKey(board => board.Id);
            entity.HasIndex(board => board.WorkspaceId);
            entity.HasIndex(board => new { board.WorkspaceId, board.Name, board.Id });
            entity.Property(board => board.Name).HasMaxLength(160).IsRequired();
            entity.Property(board => board.Notes).HasMaxLength(2048).IsRequired(false);
            entity.HasOne(board => board.Workspace)
                .WithMany(workspace => workspace.Boards)
                .HasForeignKey(board => board.WorkspaceId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(board => board.Tasks)
                .WithOne(task => task.Board)
                .HasForeignKey(task => task.BoardId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TaskListEntity>(entity =>
        {
            entity.ToTable("Lists");
            entity.HasKey(list => list.Id);
            entity.HasIndex(list => list.WorkspaceId);
            entity.HasIndex(list => new { list.WorkspaceId, list.SortOrder, list.Id });
            entity.HasIndex(list => new { list.WorkspaceId, list.NormalizedName }).IsUnique();
            entity.Property(list => list.Name).HasMaxLength(160).IsRequired();
            entity.Property(list => list.NormalizedName).HasMaxLength(180).IsRequired();
            entity.Property(list => list.Notes).HasMaxLength(2048).IsRequired();
            entity.Property(list => list.ColorHex).HasMaxLength(16).IsRequired();
            entity.Property(list => list.IconKey).HasMaxLength(64).IsRequired();
            entity.HasOne(list => list.Workspace)
                .WithMany(workspace => workspace.Lists)
                .HasForeignKey(list => list.WorkspaceId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(list => list.Items)
                .WithOne(item => item.List)
                .HasForeignKey(item => item.ListId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TaskListItemEntity>(entity =>
        {
            entity.ToTable("ListItems");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Title).HasMaxLength(240).IsRequired();
            entity.Property(item => item.Notes).HasMaxLength(8000).IsRequired();
            entity.Property(item => item.Tags).HasMaxLength(2000).IsRequired();
            entity.Property(item => item.RecurrenceKind).HasMaxLength(40).IsRequired();
            entity.HasIndex(item => new { item.ListId, item.SortOrder });
            entity.HasIndex(item => new { item.ListId, item.SortOrder, item.Id });
            entity.HasIndex(item => new { item.ListId, item.IsCompleted, item.DueAt });
            entity.HasIndex(item => item.ArchivedAt);
        });

        modelBuilder.Entity<BillingCacheMutationEntity>(entity =>
        {
            entity.ToTable("BillingCacheMutations");
            entity.HasKey(mutation => mutation.Id);
            entity.Property(mutation => mutation.Id).ValueGeneratedNever();
            entity.Property(mutation => mutation.Kind).HasMaxLength(32).IsRequired();
            entity.HasIndex(mutation => new { mutation.UserProfileId, mutation.CreatedAt });
            entity.HasOne<UserProfileEntity>().WithMany()
                .HasForeignKey(mutation => mutation.UserProfileId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<BillingCacheGenerationEntity>(entity =>
        {
            entity.ToTable("BillingCacheGenerations");
            entity.HasKey(state => state.UserProfileId);
            entity.Property(state => state.UserProfileId).ValueGeneratedNever();
            entity.Property(state => state.Generation).IsRequired();
            entity.HasOne<UserProfileEntity>().WithMany()
                .HasForeignKey(state => state.UserProfileId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserProfileEntity>(entity =>
        {
            entity.ToTable("UserProfiles");
            entity.HasKey(user => user.Id);
            entity.Property(user => user.Provider).HasMaxLength(80).IsRequired();
            entity.Property(user => user.SubjectId).HasMaxLength(220).IsRequired();
            entity.Property(user => user.DisplayName).HasMaxLength(220).IsRequired();
            entity.Property(user => user.Email).HasMaxLength(320).IsRequired();
            entity.Property(user => user.BillingEmail).HasMaxLength(320);
            entity.Property(user => user.BillingDisplayName).HasMaxLength(220);
            entity.Property(user => user.SignupPlatform).HasMaxLength(16);
            entity.Property(user => user.LastSignInPlatform).HasMaxLength(16);
            entity.Property(user => user.LastActivePlatform).HasMaxLength(16);
            entity.HasIndex(user => new { user.Provider, user.SubjectId }).IsUnique();
        });

        modelBuilder.Entity<DeletedUserProfileEntity>(entity =>
        {
            entity.ToTable("DeletedUserProfiles");
            entity.HasKey(deleted => deleted.Id);
            entity.HasIndex(deleted => deleted.UserProfileId).IsUnique();
            entity.Property(deleted => deleted.Reason).HasMaxLength(120).IsRequired();
            entity.Property(deleted => deleted.BillingProvider).HasMaxLength(40).IsRequired();
            entity.Property(deleted => deleted.BillingSubscriptionStatus).HasMaxLength(80).IsRequired();
            entity.HasMany(deleted => deleted.Warnings)
                .WithOne(warning => warning.DeletedUserProfile)
                .HasForeignKey(warning => warning.DeletedUserProfileId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DeletedUserProfileWarningEntity>(entity =>
        {
            entity.ToTable("DeletedUserProfileWarnings");
            entity.HasKey(warning => warning.Id);
            entity.HasIndex(warning => warning.DeletedUserProfileId);
            entity.Property(warning => warning.Code).HasMaxLength(120).IsRequired();
        });

        modelBuilder.Entity<UserIdentityEntity>(entity =>
        {
            entity.ToTable("UserIdentities");
            entity.HasKey(identity => identity.Id);
            entity.Property(identity => identity.Provider).HasMaxLength(40).IsRequired();
            entity.Property(identity => identity.Issuer).HasMaxLength(260).IsRequired();
            entity.Property(identity => identity.Subject).HasMaxLength(260).IsRequired();
            entity.Property(identity => identity.TenantId).HasMaxLength(120).IsRequired();
            entity.Property(identity => identity.Email).HasMaxLength(320).IsRequired();
            entity.Property(identity => identity.DisplayName).HasMaxLength(220).IsRequired();
            entity.HasIndex(identity => new { identity.Provider, identity.Issuer, identity.Subject }).IsUnique();
            entity.HasIndex(identity => identity.UserProfileId);
            entity.HasOne(identity => identity.UserProfile)
                .WithMany(user => user.Identities)
                .HasForeignKey(identity => identity.UserProfileId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserSessionEntity>(entity =>
        {
            entity.ToTable("UserSessions");
            entity.HasKey(session => session.Id);
            entity.Property(session => session.SessionKey).HasMaxLength(80).IsRequired();
            entity.Property(session => session.RefreshTokenHash).HasMaxLength(128).IsRequired();
            entity.Property(session => session.DeviceName).HasMaxLength(160).IsRequired();
            entity.Property(session => session.ClientKind).HasMaxLength(40).IsRequired();
            entity.HasIndex(session => session.SessionKey).IsUnique();
            entity.HasIndex(session => session.RefreshTokenHash).IsUnique();
            entity.HasIndex(session => new { session.UserProfileId, session.ExpiresAt });
            entity.HasIndex(session => session.UserIdentityId);
            entity.HasOne(session => session.UserProfile)
                .WithMany(user => user.Sessions)
                .HasForeignKey(session => session.UserProfileId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(session => session.UserIdentity)
                .WithMany()
                .HasForeignKey(session => session.UserIdentityId)
                .OnDelete(Database.IsSqlServer() ? DeleteBehavior.ClientSetNull : DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<AuthStateEntity>(entity =>
        {
            entity.ToTable("AuthStates");
            entity.HasKey(state => state.Id);
            entity.Property(state => state.StateHash).HasMaxLength(128).IsRequired();
            entity.Property(state => state.Provider).HasMaxLength(40).IsRequired();
            entity.Property(state => state.Purpose).HasMaxLength(40).IsRequired();
            entity.Property(state => state.ReturnUrl).HasMaxLength(1024).IsRequired();
            entity.Property(state => state.ClientKind).HasMaxLength(40).IsRequired();
            entity.Property(state => state.NonceHash).HasMaxLength(128).IsRequired();
            entity.HasIndex(state => state.StateHash).IsUnique();
            entity.HasIndex(state => state.ExpiresAt);
        });

        modelBuilder.Entity<AuthLoginCodeEntity>(entity =>
        {
            entity.ToTable("AuthLoginCodes");
            entity.HasKey(code => code.Id);
            entity.Property(code => code.CodeHash).HasMaxLength(128).IsRequired();
            entity.Property(code => code.ClientKind).HasMaxLength(40).IsRequired();
            entity.Property(code => code.DeviceName).HasMaxLength(160).IsRequired();
            entity.HasIndex(code => code.CodeHash).IsUnique();
            entity.HasIndex(code => code.ExpiresAt);
            entity.HasIndex(code => code.UserIdentityId);
            entity.HasOne(code => code.UserProfile)
                .WithMany()
                .HasForeignKey(code => code.UserProfileId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(code => code.UserIdentity)
                .WithMany()
                .HasForeignKey(code => code.UserIdentityId)
                .OnDelete(Database.IsSqlServer() ? DeleteBehavior.ClientSetNull : DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<IdentityReauthorizationGrantEntity>(entity =>
        {
            entity.ToTable("IdentityReauthorizationGrants");
            entity.HasKey(grant => grant.Id);
            entity.Property(grant => grant.HandleHash).HasMaxLength(128).IsRequired();
            entity.Property(grant => grant.ConsumedAt).IsConcurrencyToken();
            entity.HasIndex(grant => grant.HandleHash).IsUnique();
            entity.HasIndex(grant => new { grant.UserProfileId, grant.InitiatingUserSessionId, grant.ExpiresAt });
            entity.HasIndex(grant => grant.TargetUserIdentityId);
            entity.HasIndex(grant => grant.VerifiedUserIdentityId);
            entity.HasOne(grant => grant.UserProfile)
                .WithMany()
                .HasForeignKey(grant => grant.UserProfileId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AppleDeletionReauthorizationGrantEntity>(entity =>
        {
            entity.ToTable("AppleDeletionReauthorizationGrants");
            entity.HasKey(grant => grant.Id);
            entity.Property(grant => grant.HandleHash).HasMaxLength(128).IsRequired();
            entity.Property(grant => grant.ProtectedAuthorizationCode).HasMaxLength(4096).IsRequired();
            entity.Property(grant => grant.AuthorizationCodeClient).HasMaxLength(40).IsRequired();
            entity.Property(grant => grant.AppleIssuer).HasMaxLength(260).IsRequired();
            entity.Property(grant => grant.AppleSubject).HasMaxLength(260).IsRequired();
            entity.Property(grant => grant.ConsumedAt).IsConcurrencyToken();
            entity.HasIndex(grant => grant.HandleHash).IsUnique();
            entity.HasIndex(grant => new { grant.UserProfileId, grant.UserSessionId, grant.ExpiresAt });
            entity.HasOne(grant => grant.UserProfile)
                .WithMany()
                .HasForeignKey(grant => grant.UserProfileId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AccountSecurityEventEntity>(entity =>
        {
            entity.ToTable("AccountSecurityEvents");
            entity.HasKey(accountEvent => accountEvent.Id);
            entity.Property(accountEvent => accountEvent.EventType).HasMaxLength(100).IsRequired();
            entity.Property(accountEvent => accountEvent.Result).HasMaxLength(40).IsRequired();
            entity.Property(accountEvent => accountEvent.Provider).HasMaxLength(40).IsRequired();
            entity.Property(accountEvent => accountEvent.ProviderEmail).HasMaxLength(320).IsRequired();
            entity.Property(accountEvent => accountEvent.ClientKind).HasMaxLength(40).IsRequired();
            entity.Property(accountEvent => accountEvent.DeviceName).HasMaxLength(160).IsRequired();
            entity.Property(accountEvent => accountEvent.IpAddressHash).HasMaxLength(128).IsRequired();
            entity.Property(accountEvent => accountEvent.UserAgentHash).HasMaxLength(128).IsRequired();
            entity.Property(accountEvent => accountEvent.CorrelationId).HasMaxLength(160).IsRequired();
            entity.Property(accountEvent => accountEvent.MetadataJson).HasMaxLength(4000).IsRequired();
            entity.HasIndex(accountEvent => accountEvent.UserProfileId);
            entity.HasIndex(accountEvent => accountEvent.UserIdentityId);
            entity.HasIndex(accountEvent => new { accountEvent.UserProfileId, accountEvent.OccurredAt });
            entity.HasIndex(accountEvent => accountEvent.CorrelationId);
            entity.HasIndex(accountEvent => new { accountEvent.EventType, accountEvent.Result, accountEvent.OccurredAt });
        });

        modelBuilder.Entity<UserFeedbackEntity>(entity =>
        {
            entity.ToTable("UserFeedback");
            entity.HasKey(feedback => feedback.Id);
            entity.Property(feedback => feedback.Category).HasMaxLength(40).IsRequired();
            entity.Property(feedback => feedback.Message).HasMaxLength(8000).IsRequired();
            entity.Property(feedback => feedback.ContactEmail).HasMaxLength(320).IsRequired();
            entity.Property(feedback => feedback.DisplayName).HasMaxLength(220).IsRequired();
            entity.Property(feedback => feedback.ClientKind).HasMaxLength(40).IsRequired();
            entity.Property(feedback => feedback.AppVersion).HasMaxLength(80).IsRequired();
            entity.Property(feedback => feedback.PageOrView).HasMaxLength(220).IsRequired();
            entity.Property(feedback => feedback.OsOrBrowser).HasMaxLength(500).IsRequired();
            entity.Property(feedback => feedback.PlanCode).HasMaxLength(80).IsRequired();
            entity.Property(feedback => feedback.Status).HasMaxLength(40).IsRequired();
            entity.Property(feedback => feedback.Priority).HasMaxLength(16).HasDefaultValue("normal").IsRequired();
            entity.Property(feedback => feedback.ResolutionNote).HasMaxLength(4000);
            entity.Property(feedback => feedback.GithubIssueUrl).HasMaxLength(2048);
            entity.Property(feedback => feedback.TriageUpdatedBy).HasMaxLength(128);
            entity.Property(feedback => feedback.TriageRevision).IsConcurrencyToken();
            // Keep duplicate identifiers when the referenced submission is subsequently deleted.
            entity.HasIndex(feedback => feedback.DuplicateOfId);
            entity.HasIndex(feedback => new { feedback.Priority, feedback.Id });
            entity.Property(feedback => feedback.SubmissionHash).HasMaxLength(64).IsRequired();
            entity.Property(feedback => feedback.SubmissionState).HasMaxLength(32).IsRequired();
            entity.Property(feedback => feedback.MetadataJson).HasMaxLength(4000).IsRequired();
            entity.HasIndex(feedback => new { feedback.UserProfileId, feedback.CreatedAt });
            entity.HasIndex(feedback => new { feedback.Status, feedback.CreatedAt });
            entity.HasIndex(feedback => new { feedback.Category, feedback.CreatedAt });
            entity.HasIndex(feedback => new { feedback.WorkspaceId, feedback.CreatedAt });
            entity.HasIndex(feedback => new { feedback.UserProfileId, feedback.ClientSubmissionId }).IsUnique();
            entity.HasMany(feedback => feedback.Attachments)
                .WithOne(attachment => attachment.Feedback)
                .HasForeignKey(attachment => attachment.FeedbackId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserFeedbackAttachmentEntity>(entity =>
        {
            entity.ToTable("UserFeedbackAttachments");
            entity.HasKey(attachment => attachment.Id);
            entity.Property(attachment => attachment.FileName).HasMaxLength(260).IsRequired();
            entity.Property(attachment => attachment.BlobName).HasMaxLength(1024).IsRequired();
            entity.Property(attachment => attachment.StagedBlobName).HasMaxLength(1024).IsRequired();
            entity.Property(attachment => attachment.ContentType).HasMaxLength(120).IsRequired();
            entity.Property(attachment => attachment.Sha256).HasMaxLength(64).IsRequired();
            entity.Property(attachment => attachment.UploadState).HasMaxLength(32).IsRequired();
            entity.HasIndex(attachment => new { attachment.FeedbackId, attachment.ClientAttachmentId }).IsUnique();
            entity.HasIndex(attachment => new { attachment.UploadState, attachment.UploadExpiresAt });
            entity.HasIndex(attachment => new { attachment.UploadState, attachment.RetentionExpiresAt });
        });

        modelBuilder.Entity<TransactionalEmailOutboxMessageEntity>(entity =>
        {
            entity.ToTable("TransactionalEmailOutboxMessages");
            entity.HasKey(message => message.Id);
            entity.Property(message => message.Template).HasMaxLength(80).IsRequired();
            entity.Property(message => message.Status).HasMaxLength(40).IsRequired();
            entity.Property(message => message.RecipientEmail).HasMaxLength(320).IsRequired();
            entity.Property(message => message.RecipientDisplayName).HasMaxLength(220).IsRequired();
            entity.Property(message => message.Subject).HasMaxLength(300).IsRequired();
            entity.Property(message => message.BodyText).HasMaxLength(12000).IsRequired();
            entity.Property(message => message.BodyHtml).HasMaxLength(16000).IsRequired();
            entity.Property(message => message.CorrelationId).HasMaxLength(120).IsRequired();
            entity.Property(message => message.MetadataJson).HasMaxLength(4000).IsRequired();
            entity.Property(message => message.LockedBy).HasMaxLength(128).IsRequired();
            entity.Property(message => message.LastErrorCode).HasMaxLength(120).IsRequired();
            entity.Property(message => message.LastErrorMessage).HasMaxLength(1000).IsRequired();
            entity.HasIndex(message => new { message.Status, message.NextAttemptAt });
            entity.HasIndex(message => message.LockedUntil);
            entity.HasIndex(message => new { message.Template, message.CorrelationId }).IsUnique();
            entity.HasIndex(message => new { message.Template, message.RecipientEmail, message.CreatedAt });
            entity.HasIndex(message => message.UserProfileId);
        });

        modelBuilder.Entity<BillingProductEventInboxEntity>(entity =>
        {
            entity.ToTable("BillingProductEventInbox");
            entity.HasKey(message => message.Id);
            entity.Property(message => message.EventId).HasMaxLength(80).IsRequired();
            entity.Property(message => message.ProductCode).HasMaxLength(120).IsRequired();
            entity.Property(message => message.AccountId).HasMaxLength(256).IsRequired();
            entity.Property(message => message.EventType).HasMaxLength(120).IsRequired();
            entity.Property(message => message.IdempotencyKey).HasMaxLength(300).IsRequired();
            entity.Property(message => message.SourceProvider).HasMaxLength(80).IsRequired();
            entity.Property(message => message.SourceResourceType).HasMaxLength(120).IsRequired();
            entity.Property(message => message.SourceResourceId).HasMaxLength(300).IsRequired();
            entity.Property(message => message.PayloadJson).HasMaxLength(8000).IsRequired();
            entity.Property(message => message.Status).HasMaxLength(40).IsRequired();
            entity.Property(message => message.LastErrorMessage).HasMaxLength(1000).IsRequired();
            entity.Property(message => message.RequestHash).HasMaxLength(64).IsRequired();
            entity.Property(message => message.LockedBy).HasMaxLength(64).IsRequired();
            entity.Property(message => message.WorkflowVersion).HasDefaultValue(1);
            entity.Property(message => message.NextAttemptAt).HasDefaultValue(DateTimeOffset.UnixEpoch);
            entity.HasIndex(message => message.EventId).IsUnique();
            entity.HasIndex(message => message.IdempotencyKey).IsUnique();
            entity.HasIndex(message => new { message.ProductCode, message.AccountId });
            entity.HasIndex(message => new { message.Status, message.NextAttemptAt, message.Id });
            entity.HasIndex(message => message.CreatedAt);
        });

        modelBuilder.Entity<MicrosoftTodoConnectionEntity>(entity =>
        {
            entity.ToTable("MicrosoftTodoConnections");
            entity.HasKey(connection => connection.Id);
            entity.Property(connection => connection.Issuer).HasMaxLength(260).IsRequired();
            entity.Property(connection => connection.TenantId).HasMaxLength(120).IsRequired();
            entity.Property(connection => connection.Subject).HasMaxLength(260).IsRequired();
            entity.Property(connection => connection.Email).HasMaxLength(320).IsRequired();
            entity.Property(connection => connection.DisplayName).HasMaxLength(220).IsRequired();
            entity.Property(connection => connection.ProtectedAccessToken).IsRequired();
            entity.Property(connection => connection.ProtectedRefreshToken).IsRequired();
            entity.HasIndex(connection => connection.UserProfileId).IsUnique();
            entity.HasIndex(connection => new { connection.Issuer, connection.Subject }).IsUnique();
            entity.HasOne(connection => connection.UserProfile)
                .WithMany(user => user.MicrosoftTodoConnections)
                .HasForeignKey(connection => connection.UserProfileId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MicrosoftTodoConnectionStateEntity>(entity =>
        {
            entity.ToTable("MicrosoftTodoConnectionStates");
            entity.HasKey(state => state.UserProfileId);
            entity.HasOne<UserProfileEntity>()
                .WithMany()
                .HasForeignKey(state => state.UserProfileId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AttachmentBlobDeletionJobEntity>(entity =>
        {
            entity.ToTable("AttachmentBlobDeletionJobs");
            entity.HasIndex(x => new { x.CreatedAt, x.Id });
            entity.HasKey(job => job.Id);
            entity.HasIndex(job => new { job.Status, job.NextAttemptAt });
            entity.HasIndex(job => job.LockedUntil);
            entity.HasIndex(job => job.AttachmentId);
            entity.HasIndex(job => job.BlobName);
            entity.Property(job => job.BlobName).HasMaxLength(1024).IsRequired();
            entity.Property(job => job.Reason).HasMaxLength(120).IsRequired();
            entity.Property(job => job.Status).HasMaxLength(32).IsRequired();
            entity.Property(job => job.LockedBy).HasMaxLength(128).IsRequired();
            entity.Property(job => job.LastErrorCode).HasMaxLength(120).IsRequired();
            entity.Property(job => job.LastErrorMessage).HasMaxLength(500).IsRequired();
        });

        modelBuilder.Entity<WorkspaceEntity>(entity =>
        {
            entity.ToTable("Workspaces");
            entity.HasIndex(workspace => new { workspace.Name, workspace.Id });
            entity.HasKey(workspace => workspace.Id);
            entity.Property(workspace => workspace.Name).HasMaxLength(160).IsRequired();
            entity.Property(workspace => workspace.Description).HasMaxLength(500).IsRequired();
            entity.Property(workspace => workspace.Slug).HasMaxLength(180).IsRequired();
            entity.HasIndex(workspace => workspace.Slug).IsUnique();
            entity.HasIndex(workspace => workspace.DeletionToken);
        });

        modelBuilder.Entity<DeletedWorkspaceEntity>(entity =>
        {
            entity.ToTable("DeletedWorkspaces");
            entity.HasKey(deleted => deleted.Id);
            entity.HasIndex(deleted => deleted.OriginalWorkspaceId).IsUnique();
            entity.HasIndex(deleted => deleted.ExpiresAt);
            entity.HasIndex(deleted => deleted.DeletedByUserProfileId);
            entity.Property(deleted => deleted.CorrelationId).HasMaxLength(160).IsRequired();
        });

        modelBuilder.Entity<WorkspaceExportJobEntity>(entity =>
        {
            entity.ToTable("WorkspaceExportJobs");
            entity.HasIndex(x => new { x.CreatedAt, x.Id });
            entity.HasKey(job => job.Id);
            entity.HasIndex(job => new { job.Status, job.NextAttemptAt });
            entity.HasIndex(job => job.LockedUntil);
            entity.HasIndex(job => job.ExpiresAt);
            entity.HasIndex(job => new { job.RequestedByUserProfileId, job.CreatedAt });
            entity.Property(job => job.Status).HasMaxLength(32).IsRequired();
            entity.Property(job => job.BlobName).HasMaxLength(1024).IsRequired();
            entity.Property(job => job.Sha256).HasMaxLength(128).IsRequired();
            entity.Property(job => job.LockedBy).HasMaxLength(128).IsRequired();
            entity.Property(job => job.LastErrorCode).HasMaxLength(120).IsRequired();
            entity.Property(job => job.LastErrorMessage).HasMaxLength(500).IsRequired();
            entity.HasOne(job => job.Workspace)
                .WithMany()
                .HasForeignKey(job => job.WorkspaceId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(job => job.RequestedByUserProfile)
                .WithMany()
                .HasForeignKey(job => job.RequestedByUserProfileId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<WorkspaceExportArtifactEntity>(entity =>
        {
            entity.ToTable("WorkspaceExportArtifacts");
            entity.HasKey(artifact => artifact.Id);
            entity.HasIndex(artifact => new { artifact.JobId, artifact.AttemptToken }).IsUnique();
            entity.HasIndex(artifact => artifact.BlobName).IsUnique();
            entity.HasIndex(artifact => new { artifact.Stage, artifact.NextAttemptAt, artifact.Id });
            entity.Property(artifact => artifact.AttemptToken).HasMaxLength(35).IsRequired();
            entity.Property(artifact => artifact.BlobName).HasMaxLength(300).IsRequired();
            entity.Property(artifact => artifact.WriterLeaseId).HasMaxLength(36).IsRequired();
            entity.Property(artifact => artifact.Stage).HasMaxLength(32).IsRequired();
            entity.Property(artifact => artifact.LockedBy).HasMaxLength(35).IsRequired();
            entity.Property(artifact => artifact.LastErrorCode).HasMaxLength(120).IsRequired();
        });

        modelBuilder.Entity<LocalFileDeletionJobEntity>(entity =>
        {
            entity.ToTable("LocalFileDeletionJobs");
            entity.HasKey(job => job.Id);
            entity.HasIndex(job => new { job.Status, job.NextAttemptAt });
            entity.HasIndex(job => job.StoragePath);
            entity.Property(job => job.StoragePath).HasMaxLength(1024).IsRequired();
            entity.Property(job => job.Reason).HasMaxLength(120).IsRequired();
            entity.Property(job => job.Status).HasMaxLength(32).IsRequired();
            entity.Property(job => job.LastError).HasMaxLength(500).IsRequired();
        });

        modelBuilder.Entity<WorkspaceMemberEntity>(entity =>
        {
            entity.ToTable("WorkspaceMembers");
            entity.HasKey(member => member.Id);
            entity.Property(member => member.Role).HasMaxLength(80).IsRequired();
            entity.HasIndex(member => new { member.WorkspaceId, member.UserProfileId }).IsUnique();
            entity.HasOne(member => member.Workspace)
                .WithMany(workspace => workspace.Members)
                .HasForeignKey(member => member.WorkspaceId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(member => member.UserProfile)
                .WithMany(user => user.WorkspaceMemberships)
                .HasForeignKey(member => member.UserProfileId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TaskEntity>(entity =>
        {
            entity.ToTable("Tasks");
            entity.HasKey(task => task.Id);
            entity.Property(task => task.Title).HasMaxLength(240).IsRequired();
            entity.Property(task => task.Description).HasMaxLength(8000).IsRequired();
            entity.Property(task => task.Category).HasMaxLength(120).IsRequired();
            entity.Property(task => task.ColorKey).HasMaxLength(32).IsRequired();
            entity.Property(task => task.Tags).HasMaxLength(2000).IsRequired();
            entity.Property(task => task.RecurrenceKind).HasMaxLength(40).IsRequired();
            entity.Property(task => task.RecurrenceBehavior).HasMaxLength(80).IsRequired();
            entity.Property(task => task.RecurrenceTargetColumn).HasMaxLength(120).IsRequired();
            entity.HasIndex(task => new { task.BoardId, task.Category, task.PositionKey });
            entity.HasIndex(task => new { task.BoardId, task.Category, task.PositionKey, task.Id });
            entity.HasIndex(task => new { task.IsArchived, task.DueAt });
            entity.HasMany(task => task.Attachments)
                .WithOne(attachment => attachment.Task)
                .HasForeignKey(attachment => attachment.TaskId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(task => task.Steps)
                .WithOne(step => step.Task)
                .HasForeignKey(step => step.TaskId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(task => task.ActivityEntries)
                .WithOne(activity => activity.Task)
                .HasForeignKey(activity => activity.TaskId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(task => task.NoteVersions)
                .WithOne(version => version.Task)
                .HasForeignKey(version => version.TaskId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(task => task.ReminderJobs)
                .WithOne(job => job.Task)
                .HasForeignKey(job => job.TaskId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ColumnEntity>(entity =>
        {
            entity.ToTable("Columns");
            entity.HasKey(column => column.Id);
            entity.Property(column => column.ColumnName).HasMaxLength(120).IsRequired();
            entity.Property(column => column.ColorHex).HasMaxLength(16).IsRequired();
            entity.HasIndex(column => new { column.BoardId, column.Position });
            entity.HasIndex(column => new { column.BoardId, column.ColumnName }).IsUnique();
        });

        modelBuilder.Entity<TaskAttachmentEntity>(entity =>
        {
            entity.ToTable("TaskAttachments");
            entity.HasKey(attachment => attachment.Id);
            entity.Property(attachment => attachment.FileName).HasMaxLength(260).IsRequired();
            entity.Property(attachment => attachment.OriginalFileName).HasMaxLength(260).IsRequired();
            entity.Property(attachment => attachment.ContentType).HasMaxLength(120).IsRequired();
            entity.Property(attachment => attachment.Sha256).HasMaxLength(128).IsRequired();
            entity.Property(attachment => attachment.StorageProvider).HasMaxLength(64).IsRequired();
            entity.Property(attachment => attachment.BlobContainer).HasMaxLength(128).IsRequired();
            entity.Property(attachment => attachment.BlobName).HasMaxLength(1024).IsRequired();
            entity.Property(attachment => attachment.StoragePath).HasMaxLength(1024).IsRequired();
            entity.Property(attachment => attachment.UploadStatus).HasMaxLength(32).IsRequired();
            entity.Property(attachment => attachment.ClientUploadId).HasMaxLength(200).IsRequired();
            entity.Property(attachment => attachment.StorageETag).HasMaxLength(256).IsRequired();
            entity.Property(attachment => attachment.UploadFailureReasonCode).HasMaxLength(64).IsRequired();
            entity.HasIndex(attachment => new { attachment.WorkspaceId, attachment.TaskId });
            entity.HasIndex(attachment => new { attachment.WorkspaceId, attachment.ClientUploadId });
            entity.HasIndex(attachment => new { attachment.UploadStatus, attachment.UploadExpiresAt });
            entity.HasOne(attachment => attachment.Workspace)
                .WithMany()
                .HasForeignKey(attachment => attachment.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(attachment => attachment.UploadedByUserProfile)
                .WithMany()
                .HasForeignKey(attachment => attachment.UploadedByUserProfileId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<TaskStepEntity>(entity =>
        {
            entity.ToTable("TaskSteps");
            entity.HasKey(step => step.Id);
            entity.Property(step => step.Title).HasMaxLength(500).IsRequired();
            entity.HasIndex(step => new { step.TaskId, step.Position });
        });

        modelBuilder.Entity<TaskActivityEntryEntity>(entity =>
        {
            entity.ToTable("TaskActivityEntries");
            entity.HasIndex(entry => new { entry.TaskId, entry.CreatedAt, entry.Id });
            entity.HasKey(activity => activity.Id);
            entity.Property(activity => activity.Body).HasMaxLength(4000).IsRequired();
            entity.Property(activity => activity.AuthorDisplayName).HasMaxLength(220).IsRequired();
            entity.HasIndex(activity => new { activity.TaskId, activity.DeletedAt, activity.CreatedAt });
            entity.HasIndex(activity => activity.AuthorUserProfileId);
        });

        modelBuilder.Entity<AiConversationEntity>(entity =>
        {
            entity.ToTable("AiConversations");
            entity.HasKey(conversation => conversation.Id);
            entity.Property(conversation => conversation.Title).HasMaxLength(240).IsRequired();
            entity.HasIndex(conversation => new { conversation.WorkspaceId, conversation.UserProfileId, conversation.LastMessageAt });
            entity.HasIndex(conversation => new { conversation.WorkspaceId, conversation.UserProfileId, conversation.LastMessageAt, conversation.Id });
            entity.HasIndex(conversation => conversation.BoardId);
            entity.HasOne(conversation => conversation.Workspace)
                .WithMany()
                .HasForeignKey(conversation => conversation.WorkspaceId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(conversation => conversation.UserProfile)
                .WithMany()
                .HasForeignKey(conversation => conversation.UserProfileId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(conversation => conversation.Board)
                .WithMany()
                .HasForeignKey(conversation => conversation.BoardId)
                .OnDelete(Database.IsSqlServer() ? DeleteBehavior.ClientSetNull : DeleteBehavior.SetNull);
            entity.HasMany(conversation => conversation.Messages)
                .WithOne(message => message.Conversation)
                .HasForeignKey(message => message.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(conversation => conversation.Exchanges)
                .WithOne(exchange => exchange.Conversation)
                .HasForeignKey(exchange => exchange.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AiConversationMessageEntity>(entity =>
        {
            entity.ToTable("AiConversationMessages");
            entity.HasIndex(message => new { message.ConversationId, message.CreatedAt, message.Id });
            entity.HasKey(message => message.Id);
            entity.Property(message => message.Role).HasMaxLength(40).IsRequired();
            entity.Property(message => message.Content).HasMaxLength(32000).IsRequired();
            entity.Property(message => message.Provider).HasMaxLength(80).IsRequired();
            entity.Property(message => message.Model).HasMaxLength(120).IsRequired();
            entity.Property(message => message.PricingPolicyVersion).HasMaxLength(80).IsRequired();
            entity.Property(message => message.BillingReservationId).HasMaxLength(120).IsRequired();
            entity.Property(message => message.BillingUsageEventId).HasMaxLength(120).IsRequired();
            entity.Property(message => message.ClientMessageId).HasMaxLength(120).IsRequired();
            entity.HasIndex(message => new { message.ConversationId, message.CreatedAt });
            entity.HasIndex(message => new { message.ConversationId, message.ClientMessageId });
            entity.HasMany(message => message.Actions)
                .WithOne(action => action.ConversationMessage)
                .HasForeignKey(action => action.ConversationMessageId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AiConversationActionEntity>(entity =>
        {
            entity.ToTable("AiConversationActions");
            entity.HasKey(action => action.Id);
            entity.Property(action => action.Name).HasMaxLength(120).IsRequired();
            entity.Property(action => action.Description).HasMaxLength(300).IsRequired();
            entity.Property(action => action.ArgumentsJson).HasMaxLength(8000).IsRequired();
            entity.Property(action => action.Status).HasMaxLength(40).IsRequired();
            entity.Property(action => action.ResultContent).HasMaxLength(4000).IsRequired();
            entity.Property(action => action.ExecutionToken).HasMaxLength(64).IsRequired();
            entity.HasIndex(action => new { action.ConversationMessageId, action.Status });
        });

        modelBuilder.Entity<AiConversationExchangeEntity>(entity =>
        {
            entity.ToTable("AiConversationExchanges");
            entity.HasKey(exchange => exchange.Id);
            entity.Property(exchange => exchange.ClientMessageId).HasMaxLength(120).IsRequired();
            entity.Property(exchange => exchange.RequestHash).HasMaxLength(64).IsRequired();
            entity.Property(exchange => exchange.Status).HasMaxLength(40).IsRequired();
            entity.Property(exchange => exchange.BillingReservationId).HasMaxLength(120).IsRequired();
            entity.Property(exchange => exchange.BillingMeterCode).HasMaxLength(120).IsRequired();
            entity.Property(exchange => exchange.BillingFeatureKey).HasMaxLength(120).IsRequired();
            entity.Property(exchange => exchange.PricingPolicyVersion).HasMaxLength(80).IsRequired();
            entity.Property(exchange => exchange.FailureCode).HasMaxLength(120).IsRequired();
            entity.HasIndex(exchange => new { exchange.ConversationId, exchange.ClientMessageId }).IsUnique();
            entity.HasIndex(exchange => new { exchange.Status, exchange.UpdatedAt });
        });

        modelBuilder.Entity<AiAccountingOperationEntity>(entity =>
        {
            entity.ToTable("AiAccountingOperations");
            entity.HasKey(operation => operation.Id);
            entity.Property(operation => operation.Status).HasMaxLength(40).IsRequired();
            entity.Property(operation => operation.AttemptToken).HasMaxLength(64).IsRequired();
            entity.Property(operation => operation.FailureCode).HasMaxLength(120).IsRequired();
            entity.Property(operation => operation.ReservationRequestJson).HasMaxLength(16000).IsRequired();
            entity.Property(operation => operation.ReservationJson).HasMaxLength(4000).IsRequired();
            entity.Property(operation => operation.CommitRequestJson).HasMaxLength(16000).IsRequired();
            entity.Property(operation => operation.NextAttemptAt).HasDefaultValue(DateTimeOffset.UnixEpoch);
            entity.HasIndex(operation => operation.ExchangeId).IsUnique().HasFilter("\"ExchangeId\" IS NOT NULL");
            entity.HasIndex(operation => operation.DirectChatOperationId).IsUnique().HasFilter("\"DirectChatOperationId\" IS NOT NULL");
            entity.HasIndex(operation => new { operation.WorkflowVersion, operation.Status, operation.NextAttemptAt, operation.Id });
            entity.HasIndex(operation => new { operation.UserProfileId, operation.Status });
            entity.HasIndex(operation => new { operation.Status, operation.CompletedAt });
            entity.HasIndex(operation => new { operation.Status, operation.PayloadsClearedAt, operation.Id });
        });

        modelBuilder.Entity<AccountDeletionOperationEntity>(entity =>
        {
            entity.ToTable("AccountDeletionOperations");
            entity.HasKey(item => item.Id);
            entity.HasIndex(item => item.UserProfileId).IsUnique();
            entity.HasIndex(item => new { item.Status, item.NextAttemptAt, item.Id });
            entity.Property(item => item.Stage).HasMaxLength(48).IsRequired();
            entity.Property(item => item.Status).HasMaxLength(24).IsRequired();
            entity.Property(item => item.AttemptToken).HasMaxLength(64).IsRequired();
            entity.Property(item => item.FailureCode).HasMaxLength(120).IsRequired();
            entity.Property(item => item.ProtectedPayload).IsRequired();
            entity.Property(item => item.BillingOperationId).HasMaxLength(64).IsRequired();
            entity.Property(item => item.BillingRequestId).HasMaxLength(64).IsRequired();
        });

        modelBuilder.Entity<AiDirectChatOperationEntity>(entity =>
        {
            entity.ToTable("AiDirectChatOperations");
            entity.HasKey(operation => operation.Id);
            entity.Property(operation => operation.IdentityHash).HasMaxLength(64).IsRequired();
            entity.Property(operation => operation.RequestHash).HasMaxLength(64).IsRequired();
            entity.Property(operation => operation.ProtectedResponse).IsRequired();
            entity.Property(operation => operation.Status).HasMaxLength(40).IsRequired();
            entity.HasOne<WorkspaceEntity>().WithMany().HasForeignKey(operation => operation.WorkspaceId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(operation => new { operation.UserProfileId, operation.WorkspaceId, operation.IdentityHash }).IsUnique();
            entity.HasIndex(operation => new { operation.Status, operation.ResponseExpiresAt, operation.Id });
            entity.HasIndex(operation => new { operation.Status, operation.CompletedAt, operation.Id });
        });

        modelBuilder.Entity<AdminAuditEventEntity>(entity =>
        {
            entity.ToTable("AdminAuditEvents");
            entity.Property(x => x.TargetType).HasMaxLength(64);
            entity.Property(x => x.TargetKey).HasMaxLength(100);
            entity.HasIndex(x => new { x.OccurredAt, x.Id });
            entity.HasIndex(x => new { x.TargetType, x.TargetKey, x.Id });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TenantId).HasMaxLength(80);
            entity.Property(x => x.ActorObjectId).HasMaxLength(80);
            entity.Property(x => x.Action).HasMaxLength(80);
            entity.Property(x => x.Outcome).HasMaxLength(40);
            entity.Property(x => x.CorrelationId).HasMaxLength(160);
            entity.HasIndex(x => x.OccurredAt);
            entity.HasOne(x => x.Announcement).WithMany().HasForeignKey(x => x.AnnouncementId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AppAnnouncementEntity>(entity =>
        {
            entity.ToTable("AppAnnouncements");
            entity.HasKey(announcement => announcement.Id);
            entity.Property(announcement => announcement.Title).HasMaxLength(160).IsRequired();
            entity.Property(announcement => announcement.Body).HasMaxLength(2000).IsRequired();
            entity.Property(announcement => announcement.Severity).HasMaxLength(20).IsRequired();
            entity.Property(announcement => announcement.Placement).HasMaxLength(20).IsRequired();
            entity.Property(announcement => announcement.Audience).HasMaxLength(20).IsRequired();
            entity.Property(announcement => announcement.ActionText).HasMaxLength(80);
            entity.Property(announcement => announcement.ActionUrl).HasMaxLength(500);
            entity.HasIndex(announcement => new
            {
                announcement.Placement,
                announcement.Audience,
                announcement.ArchivedAt,
                announcement.StartsAt,
                announcement.EndsAt
            });
            entity.HasOne(announcement => announcement.CreatedByUserProfile)
                .WithMany()
                .HasForeignKey(announcement => announcement.CreatedByUserProfileId)
                .OnDelete(Database.IsSqlServer() ? DeleteBehavior.ClientSetNull : DeleteBehavior.SetNull);
            entity.HasMany(announcement => announcement.Dismissals)
                .WithOne(dismissal => dismissal.Announcement)
                .HasForeignKey(dismissal => dismissal.AnnouncementId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AppAnnouncementDismissalEntity>(entity =>
        {
            entity.ToTable("AppAnnouncementDismissals");
            entity.HasKey(dismissal => dismissal.Id);
            entity.HasIndex(dismissal => new { dismissal.AnnouncementId, dismissal.UserProfileId }).IsUnique();
            entity.HasIndex(dismissal => dismissal.UserProfileId);
            entity.HasOne(dismissal => dismissal.UserProfile)
                .WithMany()
                .HasForeignKey(dismissal => dismissal.UserProfileId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TaskNoteVersionEntity>(entity =>
        {
            entity.ToTable("TaskNoteVersions");
            entity.HasKey(version => version.Id);
            entity.Property(version => version.Content).IsRequired();
            entity.Property(version => version.DocumentPath).HasMaxLength(1024).IsRequired();
            entity.HasIndex(version => new { version.TaskId, version.Version }).IsUnique();
        });

        modelBuilder.Entity<TaskDependencyEntity>(entity =>
        {
            entity.ToTable("TaskDependencies");
            entity.HasKey(dependency => dependency.Id);
            entity.HasOne(dependency => dependency.BlockingTask)
                .WithMany(task => task.BlockingDependencies)
                .HasForeignKey(dependency => dependency.BlockingTaskId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(dependency => dependency.BlockedTask)
                .WithMany(task => task.BlockedByDependencies)
                .HasForeignKey(dependency => dependency.BlockedTaskId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(dependency => new { dependency.BlockingTaskId, dependency.BlockedTaskId }).IsUnique();
        });

        modelBuilder.Entity<TagCatalogStateEntity>(entity =>
        {
            entity.ToTable("TagCatalogStates");
            entity.HasKey(state => state.WorkspaceId);
            entity.Property(state => state.Status).HasMaxLength(32).IsRequired();
            entity.Property(state => state.FailureCode).HasMaxLength(80).IsRequired();
            entity.HasIndex(state => new { state.Status, state.NextAttemptAt, state.LastProcessedAt, state.WorkspaceId });
            entity.HasOne<WorkspaceEntity>().WithMany().HasForeignKey(state => state.WorkspaceId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TaskTagEntity>(entity =>
        {
            entity.ToTable("Tags");
            entity.HasKey(tag => tag.Id);
            entity.Property(tag => tag.Name).HasMaxLength(120).IsRequired();
            entity.Property(tag => tag.NormalizedName).HasMaxLength(120).IsRequired();
            entity.Property(tag => tag.ColorHex).HasMaxLength(16).IsRequired();
            entity.HasIndex(tag => new { tag.WorkspaceId, tag.NormalizedName }).IsUnique();
            entity.HasOne(tag => tag.Workspace)
                .WithMany()
                .HasForeignKey(tag => tag.WorkspaceId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TaskNotificationEntity>(entity =>
        {
            entity.ToTable("TaskNotifications");
            entity.HasKey(notification => notification.Id);
            entity.Property(notification => notification.NotificationKey).HasMaxLength(220).IsRequired();
            entity.HasIndex(notification => notification.NotificationKey).IsUnique();
            entity.HasOne(notification => notification.Task)
                .WithMany()
                .HasForeignKey(notification => notification.TaskId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TaskReminderJobEntity>(entity =>
        {
            entity.ToTable("TaskReminderJobs");
            entity.HasIndex(x => new { x.CreatedAt, x.Id });
            entity.HasKey(job => job.Id);
            entity.Property(job => job.Status).HasMaxLength(32).IsRequired();
            entity.Property(job => job.LockedBy).HasMaxLength(128).IsRequired();
            entity.Property(job => job.LastErrorCode).HasMaxLength(120).IsRequired();
            entity.Property(job => job.LastErrorMessage).HasMaxLength(500).IsRequired();
            entity.HasIndex(job => new { job.Status, job.NextAttemptAt });
            entity.HasIndex(job => new { job.Status, job.NotifyAt });
            entity.HasIndex(job => job.LockedUntil);
            entity.HasIndex(job => new { job.TaskId, job.Status });
            entity.HasIndex(job => job.UserProfileId);
            entity.HasOne(job => job.UserProfile)
                .WithMany(user => user.TaskReminderJobs)
                .HasForeignKey(job => job.UserProfileId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(job => job.Workspace)
                .WithMany()
                .HasForeignKey(job => job.WorkspaceId)
                .OnDelete(Database.IsSqlServer() ? DeleteBehavior.NoAction : DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<NotificationPushEndpointEntity>(entity =>
        {
            entity.ToTable("NotificationPushEndpoints");
            entity.HasKey(endpoint => endpoint.Id);
            entity.Property(endpoint => endpoint.Provider).HasMaxLength(40).IsRequired();
            entity.Property(endpoint => endpoint.DeviceType).HasMaxLength(40).IsRequired();
            entity.Property(endpoint => endpoint.DeviceId).HasMaxLength(180).IsRequired();
            entity.Property(endpoint => endpoint.Address).HasMaxLength(4096).IsRequired();
            entity.Property(endpoint => endpoint.SubscriptionJson).IsRequired();
            entity.Property(endpoint => endpoint.UserAgent).HasMaxLength(500).IsRequired();
            entity.Property(endpoint => endpoint.MetadataJson).HasMaxLength(2000).IsRequired();
            entity.Property(endpoint => endpoint.Status).HasMaxLength(32).IsRequired();
            entity.Property(endpoint => endpoint.LastErrorCode).HasMaxLength(120).IsRequired();
            entity.HasIndex(endpoint => new { endpoint.UserProfileId, endpoint.Provider, endpoint.DeviceId }).IsUnique();
            entity.HasIndex(endpoint => new { endpoint.UserProfileId, endpoint.Status });
            entity.HasOne(endpoint => endpoint.UserProfile)
                .WithMany(user => user.NotificationPushEndpoints)
                .HasForeignKey(endpoint => endpoint.UserProfileId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<NotificationPreferenceEntity>(entity =>
        {
            entity.ToTable("NotificationPreferences");
            entity.HasKey(preference => preference.UserProfileId);
            entity.HasOne(preference => preference.UserProfile)
                .WithOne(user => user.NotificationPreference)
                .HasForeignKey<NotificationPreferenceEntity>(preference => preference.UserProfileId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<NotificationDeliveryAttemptEntity>(entity =>
        {
            entity.ToTable("NotificationDeliveryAttempts");
            entity.HasIndex(x => new { x.CreatedAt, x.Id });
            entity.HasKey(attempt => attempt.Id);
            entity.Property(attempt => attempt.Provider).HasMaxLength(40).IsRequired();
            entity.Property(attempt => attempt.Outcome).HasMaxLength(40).IsRequired();
            entity.Property(attempt => attempt.ErrorCode).HasMaxLength(120).IsRequired();
            entity.Property(attempt => attempt.ErrorMessage).HasMaxLength(500).IsRequired();
            entity.HasIndex(attempt => attempt.TaskReminderJobId);
            entity.HasIndex(attempt => attempt.PushEndpointId);
            entity.HasIndex(attempt => attempt.CreatedAt);
            entity.HasOne(attempt => attempt.TaskReminderJob)
                .WithMany()
                .HasForeignKey(attempt => attempt.TaskReminderJobId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(attempt => attempt.PushEndpoint)
                .WithMany()
                .HasForeignKey(attempt => attempt.PushEndpointId)
                .OnDelete(Database.IsSqlServer() ? DeleteBehavior.ClientSetNull : DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<MicrosoftTodoListCacheEntity>(entity =>
        {
            entity.ToTable("MicrosoftTodoLists");
            entity.HasKey(list => list.Id);
            entity.HasIndex(list => list.UserProfileId);
            entity.Property(list => list.AccountName).HasMaxLength(320).IsRequired();
            entity.Property(list => list.ExternalListId).HasMaxLength(220).IsRequired();
            entity.Property(list => list.DisplayName).HasMaxLength(260).IsRequired();
            entity.HasIndex(list => new { list.UserProfileId, list.AccountName, list.ExternalListId }).IsUnique();
        });

        modelBuilder.Entity<MicrosoftTodoTaskCacheEntity>(entity =>
        {
            entity.ToTable("MicrosoftTodoTasks");
            entity.HasKey(task => task.Id);
            entity.HasIndex(task => task.UserProfileId);
            entity.Property(task => task.AccountName).HasMaxLength(320).IsRequired();
            entity.Property(task => task.ExternalListId).HasMaxLength(220).IsRequired();
            entity.Property(task => task.ExternalListName).HasMaxLength(260).IsRequired();
            entity.Property(task => task.ExternalTaskId).HasMaxLength(220).IsRequired();
            entity.Property(task => task.ETag).HasMaxLength(320).IsRequired();
            entity.Property(task => task.Title).HasMaxLength(500).IsRequired();
            entity.Property(task => task.Body).HasMaxLength(8000).IsRequired();
            entity.Property(task => task.Importance).HasMaxLength(40).IsRequired();
            entity.Property(task => task.Status).HasMaxLength(80).IsRequired();
            entity.Property(task => task.Categories).HasMaxLength(2000).IsRequired();
            entity.HasIndex(task => new { task.UserProfileId, task.AccountName, task.ExternalListId, task.ExternalTaskId }).IsUnique();
            entity.HasIndex(task => new { task.UserProfileId, task.AccountName, task.DueAt });
        });

        if (Database.IsSqlServer())
        {
            foreach (var entity in modelBuilder.Model.GetEntityTypes())
            {
                var table = entity.GetTableName();
                if (table is not null && CollectionRevisionTriggersV1.Tables.Contains(table))
                {
                    modelBuilder.Entity(entity.ClrType).ToTable(table, mapping => mapping.UseSqlOutputClause(false));
                }
            }
        }
    }
}
