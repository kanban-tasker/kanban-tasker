using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkspaceExportArtifacts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "WorkspaceExportArtifacts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    JobId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AttemptToken = table.Column<string>(type: "TEXT", maxLength: 35, nullable: false),
                    BlobName = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    WriterLeaseId = table.Column<string>(type: "TEXT", maxLength: 36, nullable: false),
                    WorkflowVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    Stage = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    CreationAcknowledged = table.Column<bool>(type: "INTEGER", nullable: false),
                    Deadline = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    CleanupAttemptCount = table.Column<int>(type: "INTEGER", nullable: false),
                    LockedBy = table.Column<string>(type: "TEXT", maxLength: 35, nullable: false),
                    LockedUntil = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    LastErrorCode = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkspaceExportArtifacts", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceExportArtifacts_BlobName",
                table: "WorkspaceExportArtifacts",
                column: "BlobName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceExportArtifacts_JobId_AttemptToken",
                table: "WorkspaceExportArtifacts",
                columns: new[] { "JobId", "AttemptToken" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceExportArtifacts_Stage_NextAttemptAt_Id",
                table: "WorkspaceExportArtifacts",
                columns: new[] { "Stage", "NextAttemptAt", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WorkspaceExportArtifacts");
        }
    }
}
