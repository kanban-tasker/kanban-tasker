using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class RequireTombstoneCursorProtocol : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "RuntimeCompatibility",
                keyColumn: "Name",
                keyValue: "kanban",
                columns: new[] { "MaximumApiProtocol", "MinimumApiProtocol" },
                values: new object[] { 3, 3 });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException("The pre-tombstone cursor protocol cannot be readmitted by schema rollback. Use a compatible application rollback.");
        }
    }
}
