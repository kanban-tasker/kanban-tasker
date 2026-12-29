using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class AddTaskCalendarDayFunction : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var statement in KanbanTasker.DataAccess.Queries.TaskCalendarSqlV1.Create(ActiveProvider))
                migrationBuilder.Sql(statement);

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var statement in KanbanTasker.DataAccess.Queries.TaskCalendarSqlV1.Drop(ActiveProvider))
                migrationBuilder.Sql(statement);

        }
    }
}
