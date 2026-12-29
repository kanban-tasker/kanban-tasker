using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class AdminObservability : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "TargetKey",
                table: "AdminAuditEvents",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TargetType",
                table: "AdminAuditEvents",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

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

            migrationBuilder.CreateIndex(
                name: "IX_AdminAuditEvents_OccurredAt_Id",
                table: "AdminAuditEvents",
                columns: new[] { "OccurredAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_AdminAuditEvents_TargetType_TargetKey_Id",
                table: "AdminAuditEvents",
                columns: new[] { "TargetType", "TargetKey", "Id" });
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

            migrationBuilder.DropIndex(
                name: "IX_AdminAuditEvents_OccurredAt_Id",
                table: "AdminAuditEvents");

            migrationBuilder.DropIndex(
                name: "IX_AdminAuditEvents_TargetType_TargetKey_Id",
                table: "AdminAuditEvents");

            migrationBuilder.DropColumn(
                name: "TargetKey",
                table: "AdminAuditEvents");

            migrationBuilder.DropColumn(
                name: "TargetType",
                table: "AdminAuditEvents");
        }
    }
}
