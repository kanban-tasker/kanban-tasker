using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Postgres.Migrations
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
                    WorkspaceId = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    TaskCursor = table.Column<int>(type: "integer", nullable: false),
                    ItemCursor = table.Column<int>(type: "integer", nullable: false),
                    TasksComplete = table.Column<bool>(type: "boolean", nullable: false),
                    ItemsComplete = table.Column<bool>(type: "boolean", nullable: false),
                    FailureCode = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    WorkflowVersion = table.Column<int>(type: "integer", nullable: false),
                    LastProcessedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    InvalidationVersion = table.Column<long>(type: "bigint", nullable: false),
                    FailureCount = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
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
                name: "IX_TagCatalogStates_Status_NextAttemptAt_LastProcessedAt_Works~",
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
