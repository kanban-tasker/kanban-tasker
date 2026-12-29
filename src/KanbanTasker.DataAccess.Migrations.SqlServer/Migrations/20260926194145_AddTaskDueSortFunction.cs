using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class AddTaskDueSortFunction : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var statement in KanbanTasker.DataAccess.Queries.TaskDueSortSqlV1.Create(ActiveProvider))
                migrationBuilder.Sql(statement);

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var statement in KanbanTasker.DataAccess.Queries.TaskDueSortSqlV1.Drop(ActiveProvider))
                migrationBuilder.Sql(statement);

        }
    }
}
