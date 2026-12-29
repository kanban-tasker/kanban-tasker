using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace KanbanTasker.DataAccess.Migrations.SqlServer.Migrations;

[DbContext(typeof(KanbanDbContext))]
[Migration("20261104000100_AddBillingMutationReceipts")]
public sealed class AddBillingMutationReceipts : Migration
{
    protected override void Up(MigrationBuilder builder) =>
        builder.AddColumn<int>(name: "ReceiptProtocolVersion", table: "BillingCacheMutations", type: "int", nullable: false, defaultValue: 0);
    protected override void Down(MigrationBuilder builder) =>
        builder.DropColumn(name: "ReceiptProtocolVersion", table: "BillingCacheMutations");
}
