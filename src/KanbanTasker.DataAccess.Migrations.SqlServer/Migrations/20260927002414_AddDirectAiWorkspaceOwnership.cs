using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class AddDirectAiWorkspaceOwnership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_AiDirectChatOperations_WorkspaceId",
                table: "AiDirectChatOperations",
                column: "WorkspaceId");

            migrationBuilder.AddForeignKey(
                name: "FK_AiDirectChatOperations_Workspaces_WorkspaceId",
                table: "AiDirectChatOperations",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AiDirectChatOperations_Workspaces_WorkspaceId",
                table: "AiDirectChatOperations");

            migrationBuilder.DropIndex(
                name: "IX_AiDirectChatOperations_WorkspaceId",
                table: "AiDirectChatOperations");
        }
    }
}
