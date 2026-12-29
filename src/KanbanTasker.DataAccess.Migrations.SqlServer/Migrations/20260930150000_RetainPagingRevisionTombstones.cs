using KanbanTasker.DataAccess.Queries;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace KanbanTasker.DataAccess.Migrations.SqlServer.Migrations;

[DbContext(typeof(KanbanDbContext))]
[Migration("20260930150000_RetainPagingRevisionTombstones")]
public sealed class RetainPagingRevisionTombstones : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        foreach (var command in CollectionRevisionTombstonesV3.Install(ActiveProvider ?? throw new InvalidOperationException("Migration provider is required.")))
            migrationBuilder.Sql(command);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Paging revision tombstone protection cannot be removed by schema rollback. Use a compatible application rollback.");
}
