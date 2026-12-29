using KanbanTasker.DataAccess;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Sqlite.Migrations;

[DbContext(typeof(KanbanDbContext))]
[Migration("20260720190010_RepairBlankBoardNames")]
public partial class RepairBlankBoardNames : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("UPDATE \"Boards\" SET \"Name\" = 'Untitled board' WHERE \"Name\" IS NULL OR trim(replace(replace(replace(\"Name\", char(9), ''), char(10), ''), char(13), '')) = ''; ");

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
