using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddScheduleOccurrenceOverlap : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Older derived rows have no end-time scalar. Expire them for owned cleanup/rebuild, never serve zero defaults.
            migrationBuilder.Sql("""UPDATE "ScheduleProjections" SET "ExpiresAt" = TIMESTAMP '1970-01-01 00:00:00' WHERE "WorkflowVersion" < 3""");

            migrationBuilder.AddColumn<long>(
                name: "EndsAtTicks",
                table: "ScheduleProjectionOccurrences",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleProjectionOccurrences_Overlap",
                table: "ScheduleProjectionOccurrences",
                columns: new[] { "ProjectionId", "EndsAtTicks", "StartsAtTicks" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ScheduleProjectionOccurrences_Overlap",
                table: "ScheduleProjectionOccurrences");

            migrationBuilder.DropColumn(
                name: "EndsAtTicks",
                table: "ScheduleProjectionOccurrences");
        }
    }
}
