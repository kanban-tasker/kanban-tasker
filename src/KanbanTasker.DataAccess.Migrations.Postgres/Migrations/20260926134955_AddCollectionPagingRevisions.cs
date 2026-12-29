using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddCollectionPagingRevisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CollectionRevisions",
                columns: table => new
                {
                    Scope = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CollectionRevisions", x => x.Scope);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Workspaces_Name_Id",
                table: "Workspaces",
                columns: new[] { "Name", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_Tasks_BoardId_Category_PositionKey_Id",
                table: "Tasks",
                columns: new[] { "BoardId", "Category", "PositionKey", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_TaskActivityEntries_TaskId_CreatedAt_Id",
                table: "TaskActivityEntries",
                columns: new[] { "TaskId", "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_Lists_WorkspaceId_SortOrder_Id",
                table: "Lists",
                columns: new[] { "WorkspaceId", "SortOrder", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_ListItems_ListId_SortOrder_Id",
                table: "ListItems",
                columns: new[] { "ListId", "SortOrder", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_Boards_WorkspaceId_Name_Id",
                table: "Boards",
                columns: new[] { "WorkspaceId", "Name", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_AiConversations_WorkspaceId_UserProfileId_LastMessageAt_Id",
                table: "AiConversations",
                columns: new[] { "WorkspaceId", "UserProfileId", "LastMessageAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_AiConversationMessages_ConversationId_CreatedAt_Id",
                table: "AiConversationMessages",
                columns: new[] { "ConversationId", "CreatedAt", "Id" });

            foreach (var command in Queries.CollectionRevisionTriggersV1.Create(ActiveProvider))
            {
                migrationBuilder.Sql(command);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var command in Queries.CollectionRevisionTriggersV1.Drop(ActiveProvider))
            {
                migrationBuilder.Sql(command);
            }

            migrationBuilder.DropTable(
                name: "CollectionRevisions");

            migrationBuilder.DropIndex(
                name: "IX_Workspaces_Name_Id",
                table: "Workspaces");

            migrationBuilder.DropIndex(
                name: "IX_Tasks_BoardId_Category_PositionKey_Id",
                table: "Tasks");

            migrationBuilder.DropIndex(
                name: "IX_TaskActivityEntries_TaskId_CreatedAt_Id",
                table: "TaskActivityEntries");

            migrationBuilder.DropIndex(
                name: "IX_Lists_WorkspaceId_SortOrder_Id",
                table: "Lists");

            migrationBuilder.DropIndex(
                name: "IX_ListItems_ListId_SortOrder_Id",
                table: "ListItems");

            migrationBuilder.DropIndex(
                name: "IX_Boards_WorkspaceId_Name_Id",
                table: "Boards");

            migrationBuilder.DropIndex(
                name: "IX_AiConversations_WorkspaceId_UserProfileId_LastMessageAt_Id",
                table: "AiConversations");

            migrationBuilder.DropIndex(
                name: "IX_AiConversationMessages_ConversationId_CreatedAt_Id",
                table: "AiConversationMessages");
        }
    }
}
