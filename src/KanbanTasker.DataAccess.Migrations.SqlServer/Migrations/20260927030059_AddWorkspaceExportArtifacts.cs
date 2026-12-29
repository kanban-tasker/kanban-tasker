using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.SqlServer.Migrations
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
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JobId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AttemptToken = table.Column<string>(type: "nvarchar(35)", maxLength: 35, nullable: false),
                    BlobName = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    WriterLeaseId = table.Column<string>(type: "nvarchar(36)", maxLength: 36, nullable: false),
                    WorkflowVersion = table.Column<int>(type: "int", nullable: false),
                    Stage = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    CreationAcknowledged = table.Column<bool>(type: "bit", nullable: false),
                    Deadline = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CleanupAttemptCount = table.Column<int>(type: "int", nullable: false),
                    LockedBy = table.Column<string>(type: "nvarchar(35)", maxLength: 35, nullable: false),
                    LockedUntil = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastErrorCode = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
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
