using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Postgres.Mcp
{
    /// <inheritdoc />
    public partial class McpAuthorizationTransactions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AuthorizationTransactions",
                schema: "mcp",
                columns: table => new
                {
                    HandleHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    BrowserBindingHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ProtectedRequest = table.Column<string>(type: "character varying(16384)", maxLength: 16384, nullable: false),
                    RecoveryEpoch = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UserProfileId = table.Column<int>(type: "integer", nullable: true),
                    SessionBindingHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ConsumedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuthorizationTransactions", x => x.HandleHash);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AuthorizationTransactions_ExpiresAt",
                schema: "mcp",
                table: "AuthorizationTransactions",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_AuthorizationTransactions_UserProfileId",
                schema: "mcp",
                table: "AuthorizationTransactions",
                column: "UserProfileId");

            // Optional cross-context ownership must not block ordinary account deletion.
            migrationBuilder.Sql("""
                ALTER TABLE mcp."AuthorizationTransactions"
                    ADD CONSTRAINT "FK_McpAuthorizationTransactions_UserProfiles"
                    FOREIGN KEY ("UserProfileId") REFERENCES public."UserProfiles" ("Id") ON DELETE CASCADE;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AuthorizationTransactions",
                schema: "mcp");
        }
    }
}
