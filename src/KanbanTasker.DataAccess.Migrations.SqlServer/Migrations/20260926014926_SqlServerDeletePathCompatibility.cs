using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class SqlServerDeletePathCompatibility : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AiConversations_Boards_BoardId",
                table: "AiConversations");

            migrationBuilder.DropForeignKey(
                name: "FK_AppAnnouncements_UserProfiles_CreatedByUserProfileId",
                table: "AppAnnouncements");

            migrationBuilder.DropForeignKey(
                name: "FK_AuthLoginCodes_UserIdentities_UserIdentityId",
                table: "AuthLoginCodes");

            migrationBuilder.DropForeignKey(
                name: "FK_NotificationDeliveryAttempts_NotificationPushEndpoints_PushEndpointId",
                table: "NotificationDeliveryAttempts");

            migrationBuilder.DropForeignKey(
                name: "FK_TaskReminderJobs_Workspaces_WorkspaceId",
                table: "TaskReminderJobs");

            migrationBuilder.DropForeignKey(
                name: "FK_UserSessions_UserIdentities_UserIdentityId",
                table: "UserSessions");

            migrationBuilder.AddForeignKey(
                name: "FK_AiConversations_Boards_BoardId",
                table: "AiConversations",
                column: "BoardId",
                principalTable: "Boards",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_AppAnnouncements_UserProfiles_CreatedByUserProfileId",
                table: "AppAnnouncements",
                column: "CreatedByUserProfileId",
                principalTable: "UserProfiles",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_AuthLoginCodes_UserIdentities_UserIdentityId",
                table: "AuthLoginCodes",
                column: "UserIdentityId",
                principalTable: "UserIdentities",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_NotificationDeliveryAttempts_NotificationPushEndpoints_PushEndpointId",
                table: "NotificationDeliveryAttempts",
                column: "PushEndpointId",
                principalTable: "NotificationPushEndpoints",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_TaskReminderJobs_Workspaces_WorkspaceId",
                table: "TaskReminderJobs",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_UserSessions_UserIdentities_UserIdentityId",
                table: "UserSessions",
                column: "UserIdentityId",
                principalTable: "UserIdentities",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Corrected historical SQL Server migrations already use these NO ACTION relationships.
            // Reintroducing SET NULL/CASCADE here would restore the invalid multiple-cascade graph.
        }
    }
}
