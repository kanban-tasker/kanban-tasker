using KanbanTasker.DataAccess.SharedState;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace KanbanTasker.DataAccess.Migrations.Postgres.Migrations;

[DbContext(typeof(KanbanDbContext))]
[Migration("20261012000100_AddPostgresSharedState")]
public sealed class AddPostgresSharedState : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(PostgresSharedStateSchemaV1.Install);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(PostgresSharedStateSchemaV1.Remove);
}
