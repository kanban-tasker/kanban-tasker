using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AdminAuditTargets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "TargetKey",
                table: "AdminAuditEvents",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TargetType",
                table: "AdminAuditEvents",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AdminAuditEvents_OccurredAt_Id",
                table: "AdminAuditEvents",
                columns: new[] { "OccurredAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_AdminAuditEvents_TargetType_TargetKey_Id",
                table: "AdminAuditEvents",
                columns: new[] { "TargetType", "TargetKey", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AdminAuditEvents_OccurredAt_Id",
                table: "AdminAuditEvents");

            migrationBuilder.DropIndex(
                name: "IX_AdminAuditEvents_TargetType_TargetKey_Id",
                table: "AdminAuditEvents");

            migrationBuilder.DropColumn(
                name: "TargetKey",
                table: "AdminAuditEvents");

            migrationBuilder.DropColumn(
                name: "TargetType",
                table: "AdminAuditEvents");
        }
    }
}
