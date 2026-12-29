using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkspaceDeletionAndExports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DeletionStartedAt",
                table: "Workspaces",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DeletionToken",
                table: "Workspaces",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "DeletedWorkspaces",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    OriginalWorkspaceId = table.Column<int>(type: "integer", nullable: false),
                    DeletedByUserProfileId = table.Column<int>(type: "integer", nullable: true),
                    CorrelationId = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    DeletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    MemberCount = table.Column<int>(type: "integer", nullable: false),
                    BoardCount = table.Column<int>(type: "integer", nullable: false),
                    TaskCount = table.Column<int>(type: "integer", nullable: false),
                    ListCount = table.Column<int>(type: "integer", nullable: false),
                    ListItemCount = table.Column<int>(type: "integer", nullable: false),
                    AttachmentCount = table.Column<int>(type: "integer", nullable: false),
                    AttachmentBytes = table.Column<long>(type: "bigint", nullable: false),
                    AiConversationCount = table.Column<int>(type: "integer", nullable: false),
                    ReminderCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeletedWorkspaces", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "LocalFileDeletionJobs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    StoragePath = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    Reason = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    AttemptCount = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastError = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LocalFileDeletionJobs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WorkspaceExportJobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<int>(type: "integer", nullable: true),
                    RequestedByUserProfileId = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    BlobName = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    AttemptCount = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LockedBy = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    LockedUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastErrorCode = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    LastErrorMessage = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkspaceExportJobs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkspaceExportJobs_UserProfiles_RequestedByUserProfileId",
                        column: x => x.RequestedByUserProfileId,
                        principalTable: "UserProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_WorkspaceExportJobs_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Workspaces_DeletionToken",
                table: "Workspaces",
                column: "DeletionToken");

            migrationBuilder.CreateIndex(
                name: "IX_DeletedWorkspaces_DeletedByUserProfileId",
                table: "DeletedWorkspaces",
                column: "DeletedByUserProfileId");

            migrationBuilder.CreateIndex(
                name: "IX_DeletedWorkspaces_ExpiresAt",
                table: "DeletedWorkspaces",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_DeletedWorkspaces_OriginalWorkspaceId",
                table: "DeletedWorkspaces",
                column: "OriginalWorkspaceId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LocalFileDeletionJobs_Status_NextAttemptAt",
                table: "LocalFileDeletionJobs",
                columns: new[] { "Status", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "IX_LocalFileDeletionJobs_StoragePath",
                table: "LocalFileDeletionJobs",
                column: "StoragePath");

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceExportJobs_ExpiresAt",
                table: "WorkspaceExportJobs",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceExportJobs_LockedUntil",
                table: "WorkspaceExportJobs",
                column: "LockedUntil");

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceExportJobs_RequestedByUserProfileId_CreatedAt",
                table: "WorkspaceExportJobs",
                columns: new[] { "RequestedByUserProfileId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceExportJobs_Status_NextAttemptAt",
                table: "WorkspaceExportJobs",
                columns: new[] { "Status", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceExportJobs_WorkspaceId",
                table: "WorkspaceExportJobs",
                column: "WorkspaceId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DeletedWorkspaces");

            migrationBuilder.DropTable(
                name: "LocalFileDeletionJobs");

            migrationBuilder.DropTable(
                name: "WorkspaceExportJobs");

            migrationBuilder.DropIndex(
                name: "IX_Workspaces_DeletionToken",
                table: "Workspaces");

            migrationBuilder.DropColumn(
                name: "DeletionStartedAt",
                table: "Workspaces");

            migrationBuilder.DropColumn(
                name: "DeletionToken",
                table: "Workspaces");
        }
    }
}
