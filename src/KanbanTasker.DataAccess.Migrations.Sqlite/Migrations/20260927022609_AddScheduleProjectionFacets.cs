using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddScheduleProjectionFacets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "FacetCount",
                table: "ScheduleProjections",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "FacetCount",
                table: "ScheduleProjectionBudgets",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateTable(
                name: "ScheduleProjectionFacets",
                columns: table => new
                {
                    ProjectionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Ordinal = table.Column<long>(type: "INTEGER", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    KeyHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Value = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    NormalizedValue = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    Rank = table.Column<int>(type: "INTEGER", nullable: false),
                    BoardId = table.Column<int>(type: "INTEGER", nullable: true),
                    WorkspaceId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScheduleProjectionFacets", x => new { x.ProjectionId, x.Ordinal });
                    table.ForeignKey(
                        name: "FK_ScheduleProjectionFacets_ScheduleProjections_ProjectionId",
                        column: x => x.ProjectionId,
                        principalTable: "ScheduleProjections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.UpdateData(
                table: "RuntimeCompatibility",
                keyColumn: "Name",
                keyValue: "kanban",
                columns: new[] { "MaximumApiProtocol", "MaximumWorkerProtocol", "MinimumApiProtocol", "MinimumWorkerProtocol" },
                values: new object[] { 2, 2, 2, 2 });

            migrationBuilder.UpdateData(
                table: "ScheduleProjectionBudgets",
                keyColumn: "Name",
                keyValue: "calendar",
                column: "FacetCount",
                value: 0L);

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleProjectionFacets_ProjectionId_Kind_KeyHash",
                table: "ScheduleProjectionFacets",
                columns: new[] { "ProjectionId", "Kind", "KeyHash" },
                unique: true);

            foreach (var statement in KanbanTasker.DataAccess.Queries.ScheduleFacetBudgetTriggersV1.Create(ActiveProvider))
                migrationBuilder.Sql(statement);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var statement in KanbanTasker.DataAccess.Queries.ScheduleFacetBudgetTriggersV1.Drop(ActiveProvider))
                migrationBuilder.Sql(statement);

            migrationBuilder.DropTable(
                name: "ScheduleProjectionFacets");

            migrationBuilder.DropColumn(
                name: "FacetCount",
                table: "ScheduleProjections");

            migrationBuilder.DropColumn(
                name: "FacetCount",
                table: "ScheduleProjectionBudgets");

            migrationBuilder.UpdateData(
                table: "RuntimeCompatibility",
                keyColumn: "Name",
                keyValue: "kanban",
                columns: new[] { "MaximumApiProtocol", "MaximumWorkerProtocol", "MinimumApiProtocol", "MinimumWorkerProtocol" },
                values: new object[] { 1, 1, 1, 1 });
        }
    }
}
