using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class FenceConversionResultDeletion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "LiveTaskId",
                table: "ListItemConversionReceipts",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ListItemConversionReceipts_LiveTaskId",
                table: "ListItemConversionReceipts",
                column: "LiveTaskId");

            migrationBuilder.AddForeignKey(
                name: "FK_ListItemConversionReceipts_Tasks_LiveTaskId",
                table: "ListItemConversionReceipts",
                column: "LiveTaskId",
                principalTable: "Tasks",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException("Conversion result-deletion fencing cannot be removed by schema rollback. Use a compatible application rollback.");
        }
    }
}
