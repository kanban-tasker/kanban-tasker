using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddListItemTagProjection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ListItemTagMemberships",
                columns: table => new
                {
                    ItemId = table.Column<int>(type: "integer", nullable: false),
                    Ordinal = table.Column<int>(type: "integer", nullable: false),
                    ListId = table.Column<int>(type: "integer", nullable: false),
                    IsUntagged = table.Column<bool>(type: "boolean", nullable: false),
                    Value = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    NormalizedValue = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    KeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SortPrefix = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ListItemTagMemberships", x => new { x.ItemId, x.Ordinal });
                    table.ForeignKey(
                        name: "FK_ListItemTagMemberships_ListItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "ListItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ListItemTagProjectionStates",
                columns: table => new
                {
                    ListId = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    ItemCursor = table.Column<int>(type: "integer", nullable: false),
                    InvalidationVersion = table.Column<long>(type: "bigint", nullable: false),
                    CompletedVersion = table.Column<long>(type: "bigint", nullable: false),
                    WorkflowVersion = table.Column<int>(type: "integer", nullable: false),
                    FailureCode = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    FailureCount = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastProcessedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ListItemTagProjectionStates", x => x.ListId);
                    table.ForeignKey(
                        name: "FK_ListItemTagProjectionStates_Lists_ListId",
                        column: x => x.ListId,
                        principalTable: "Lists",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ListItemTagMemberships_ListId_KeyHash_ItemId",
                table: "ListItemTagMemberships",
                columns: new[] { "ListId", "KeyHash", "ItemId" });

            migrationBuilder.CreateIndex(
                name: "IX_ListItemTagMemberships_ListId_SortPrefix_ItemId",
                table: "ListItemTagMemberships",
                columns: new[] { "ListId", "SortPrefix", "ItemId" });

            migrationBuilder.CreateIndex(
                name: "IX_ListItemTagProjectionStates_Status_NextAttemptAt_LastProces~",
                table: "ListItemTagProjectionStates",
                columns: new[] { "Status", "NextAttemptAt", "LastProcessedAt", "ListId" });

            foreach (var command in Queries.ListItemTagProjectionTriggersV1.Create(ActiveProvider))
                migrationBuilder.Sql(command);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var command in Queries.ListItemTagProjectionTriggersV1.Drop(ActiveProvider))
                migrationBuilder.Sql(command);

            migrationBuilder.DropTable(
                name: "ListItemTagMemberships");

            migrationBuilder.DropTable(
                name: "ListItemTagProjectionStates");
        }
    }
}
