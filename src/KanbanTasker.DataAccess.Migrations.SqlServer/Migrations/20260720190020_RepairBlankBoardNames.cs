using KanbanTasker.DataAccess;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.SqlServer.Migrations;

[DbContext(typeof(KanbanDbContext))]
[Migration("20260720190020_RepairBlankBoardNames")]
public partial class RepairBlankBoardNames : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("UPDATE [Boards] SET [Name] = N'Untitled board' WHERE [Name] IS NULL OR LTRIM(RTRIM(REPLACE(REPLACE(REPLACE([Name], CHAR(9), N''), CHAR(10), N''), CHAR(13), N''))) = N''; ");

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
