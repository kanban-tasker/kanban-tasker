using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddRuntimeTopologyAdmission : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RuntimeMemberships",
                columns: table => new
                {
                    ProcessId = table.Column<Guid>(type: "uuid", nullable: false),
                    Epoch = table.Column<long>(type: "bigint", nullable: false),
                    LeaseExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RuntimeMemberships", x => x.ProcessId);
                });

            migrationBuilder.CreateTable(
                name: "RuntimeTopology",
                columns: table => new
                {
                    Name = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Epoch = table.Column<long>(type: "bigint", nullable: false),
                    Mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Deployment = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ConfigurationHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Draining = table.Column<bool>(type: "boolean", nullable: false),
                    DrainToken = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RuntimeTopology", x => x.Name);
                });

            migrationBuilder.InsertData(
                table: "RuntimeTopology",
                columns: new[] { "Name", "ConfigurationHash", "Deployment", "DrainToken", "Draining", "Epoch", "Mode" },
                values: new object[] { "kanban", null, null, null, false, 1L, "Single" });

            migrationBuilder.CreateIndex(
                name: "IX_RuntimeMemberships_Epoch_LeaseExpiresAt",
                table: "RuntimeMemberships",
                columns: new[] { "Epoch", "LeaseExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "IX_RuntimeMemberships_LeaseExpiresAt",
                table: "RuntimeMemberships",
                column: "LeaseExpiresAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RuntimeMemberships");

            migrationBuilder.DropTable(
                name: "RuntimeTopology");
        }
    }
}
