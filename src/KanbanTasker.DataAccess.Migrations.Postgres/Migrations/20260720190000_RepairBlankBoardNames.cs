using KanbanTasker.DataAccess;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Postgres.Migrations;

[DbContext(typeof(KanbanDbContext))]
[Migration("20260720190000_RepairBlankBoardNames")]
public partial class RepairBlankBoardNames : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("UPDATE \"Boards\" SET \"Name\" = 'Untitled board' WHERE \"Name\" IS NULL OR regexp_replace(\"Name\", '[[:space:]]', '', 'g') = ''; ");

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
