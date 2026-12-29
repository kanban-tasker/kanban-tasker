using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Postgres.Migrations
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
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AddColumn<long>(
                name: "DirectChatOperationId",
                table: "AiAccountingOperations",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AiDirectChatOperations",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserProfileId = table.Column<int>(type: "integer", nullable: false),
                    WorkspaceId = table.Column<int>(type: "integer", nullable: false),
                    IdentityHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    RequestHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ProtectedResponse = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ResponseExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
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
                name: "IX_AiDirectChatOperations_UserProfileId_WorkspaceId_IdentityHa~",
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
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AiAccountingOperations_ExchangeId",
                table: "AiAccountingOperations",
                column: "ExchangeId",
                unique: true);
        }
    }
}
