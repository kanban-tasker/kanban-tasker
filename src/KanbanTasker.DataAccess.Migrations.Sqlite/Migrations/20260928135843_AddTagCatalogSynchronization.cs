using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddTagCatalogSynchronization : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TagCatalogStates",
                columns: table => new
                {
                    WorkspaceId = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    TaskCursor = table.Column<int>(type: "INTEGER", nullable: false),
                    ItemCursor = table.Column<int>(type: "INTEGER", nullable: false),
                    TasksComplete = table.Column<bool>(type: "INTEGER", nullable: false),
                    ItemsComplete = table.Column<bool>(type: "INTEGER", nullable: false),
                    FailureCode = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    WorkflowVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    LastProcessedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    InvalidationVersion = table.Column<long>(type: "INTEGER", nullable: false),
                    FailureCount = table.Column<int>(type: "INTEGER", nullable: false),
                    NextAttemptAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TagCatalogStates", x => x.WorkspaceId);
                    table.ForeignKey(
                        name: "FK_TagCatalogStates_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TagCatalogStates_Status_NextAttemptAt_LastProcessedAt_WorkspaceId",
                table: "TagCatalogStates",
                columns: new[] { "Status", "NextAttemptAt", "LastProcessedAt", "WorkspaceId" });

            foreach (var command in Queries.TagCatalogTriggersV1.Create(ActiveProvider))
            {
                migrationBuilder.Sql(command);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var command in Queries.TagCatalogTriggersV1.Drop(ActiveProvider))
            {
                migrationBuilder.Sql(command);
            }

            migrationBuilder.DropTable(
                name: "TagCatalogStates");
        }
    }
}
