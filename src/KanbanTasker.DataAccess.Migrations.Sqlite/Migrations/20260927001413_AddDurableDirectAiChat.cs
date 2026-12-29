using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddDurableDirectAiChat : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AiAccountingOperations_ExchangeId",
                table: "AiAccountingOperations");

            migrationBuilder.AlterColumn<long>(
                name: "ExchangeId",
                table: "AiAccountingOperations",
                type: "INTEGER",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "INTEGER");

            migrationBuilder.AddColumn<long>(
                name: "DirectChatOperationId",
                table: "AiAccountingOperations",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AiDirectChatOperations",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    UserProfileId = table.Column<int>(type: "INTEGER", nullable: false),
                    WorkspaceId = table.Column<int>(type: "INTEGER", nullable: false),
                    IdentityHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    RequestHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ProtectedResponse = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    ResponseExpiresAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    CompletedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiDirectChatOperations", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AiAccountingOperations_DirectChatOperationId",
                table: "AiAccountingOperations",
                column: "DirectChatOperationId",
                unique: true,
                filter: "\"DirectChatOperationId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AiAccountingOperations_ExchangeId",
                table: "AiAccountingOperations",
                column: "ExchangeId",
                unique: true,
                filter: "\"ExchangeId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AiDirectChatOperations_Status_CompletedAt_Id",
                table: "AiDirectChatOperations",
                columns: new[] { "Status", "CompletedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_AiDirectChatOperations_Status_ResponseExpiresAt_Id",
                table: "AiDirectChatOperations",
                columns: new[] { "Status", "ResponseExpiresAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_AiDirectChatOperations_UserProfileId_WorkspaceId_IdentityHash",
                table: "AiDirectChatOperations",
                columns: new[] { "UserProfileId", "WorkspaceId", "IdentityHash" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AiDirectChatOperations");

            migrationBuilder.DropIndex(
                name: "IX_AiAccountingOperations_DirectChatOperationId",
                table: "AiAccountingOperations");

            migrationBuilder.DropIndex(
                name: "IX_AiAccountingOperations_ExchangeId",
                table: "AiAccountingOperations");

            migrationBuilder.DropColumn(
                name: "DirectChatOperationId",
                table: "AiAccountingOperations");

            migrationBuilder.AlterColumn<long>(
                name: "ExchangeId",
                table: "AiAccountingOperations",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "INTEGER",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AiAccountingOperations_ExchangeId",
                table: "AiAccountingOperations",
                column: "ExchangeId",
                unique: true);
        }
    }
}
