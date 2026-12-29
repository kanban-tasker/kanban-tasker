using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddRuntimeProtocolCompatibility : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RuntimeCompatibility",
                columns: table => new
                {
                    Name = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    MinimumApiProtocol = table.Column<int>(type: "integer", nullable: false),
                    MaximumApiProtocol = table.Column<int>(type: "integer", nullable: false),
                    MinimumWorkerProtocol = table.Column<int>(type: "integer", nullable: false),
                    MaximumWorkerProtocol = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RuntimeCompatibility", x => x.Name);
                });

            migrationBuilder.InsertData(
                table: "RuntimeCompatibility",
                columns: new[] { "Name", "MaximumApiProtocol", "MaximumWorkerProtocol", "MinimumApiProtocol", "MinimumWorkerProtocol" },
                values: new object[] { "kanban", 1, 1, 1, 1 });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RuntimeCompatibility");
        }
    }
}
