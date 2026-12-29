using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddAiAccountingPayloadRetention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PayloadsClearedAt",
                table: "AiAccountingOperations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AiAccountingOperations_Status_PayloadsClearedAt_Id",
                table: "AiAccountingOperations",
                columns: new[] { "Status", "PayloadsClearedAt", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AiAccountingOperations_Status_PayloadsClearedAt_Id",
                table: "AiAccountingOperations");

            migrationBuilder.DropColumn(
                name: "PayloadsClearedAt",
                table: "AiAccountingOperations");
        }
    }
}
