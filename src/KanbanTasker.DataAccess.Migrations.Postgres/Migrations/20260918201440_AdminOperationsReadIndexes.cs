using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AdminOperationsReadIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceExportJobs_CreatedAt_Id",
                table: "WorkspaceExportJobs",
                columns: new[] { "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_TaskReminderJobs_CreatedAt_Id",
                table: "TaskReminderJobs",
                columns: new[] { "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_NotificationDeliveryAttempts_CreatedAt_Id",
                table: "NotificationDeliveryAttempts",
                columns: new[] { "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_AttachmentBlobDeletionJobs_CreatedAt_Id",
                table: "AttachmentBlobDeletionJobs",
                columns: new[] { "CreatedAt", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_WorkspaceExportJobs_CreatedAt_Id",
                table: "WorkspaceExportJobs");

            migrationBuilder.DropIndex(
                name: "IX_TaskReminderJobs_CreatedAt_Id",
                table: "TaskReminderJobs");

            migrationBuilder.DropIndex(
                name: "IX_NotificationDeliveryAttempts_CreatedAt_Id",
                table: "NotificationDeliveryAttempts");

            migrationBuilder.DropIndex(
                name: "IX_AttachmentBlobDeletionJobs_CreatedAt_Id",
                table: "AttachmentBlobDeletionJobs");
        }
    }
}
