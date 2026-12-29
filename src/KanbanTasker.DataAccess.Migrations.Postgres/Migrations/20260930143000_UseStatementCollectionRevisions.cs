using KanbanTasker.DataAccess.Queries;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace KanbanTasker.DataAccess.Migrations.Postgres.Migrations;

[DbContext(typeof(KanbanDbContext))]
[Migration("20260930143000_UseStatementCollectionRevisions")]
public sealed class UseStatementCollectionRevisions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        foreach (var command in PostgresCollectionRevisionTriggersV2.Install())
            migrationBuilder.Sql(command);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        foreach (var command in PostgresCollectionRevisionTriggersV2.RestoreV1())
            migrationBuilder.Sql(command);
    }
}
