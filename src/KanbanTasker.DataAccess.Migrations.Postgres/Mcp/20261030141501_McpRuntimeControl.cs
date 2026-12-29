using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Postgres.Mcp
{
    /// <inheritdoc />
    public partial class McpRuntimeControl : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RuntimeControl",
                schema: "mcp",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    WritesEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RuntimeControl", x => x.Id);
                    table.CheckConstraint("CK_McpRuntimeControl_Revision", "\"Revision\" > 0");
                    table.CheckConstraint("CK_McpRuntimeControl_Singleton", "\"Id\" = 1");
                    table.CheckConstraint("CK_McpRuntimeControl_Writes", "\"Enabled\" OR NOT \"WritesEnabled\"");
                });

            // Configuration remains disabled by default. This independent database
            // gate preserves a later operator stop across API restarts and replicas.
            migrationBuilder.Sql("""
                INSERT INTO mcp."RuntimeControl" ("Id", "Enabled", "WritesEnabled", "Revision", "UpdatedAt")
                VALUES (1, TRUE, TRUE, 1, CURRENT_TIMESTAMP);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RuntimeControl",
                schema: "mcp");
        }
    }
}
