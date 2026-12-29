using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddSessionIdentityProvenance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "UserIdentityId",
                table: "UserSessions",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TargetUserIdentityId",
                table: "AuthStates",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "UserIdentityId",
                table: "AuthLoginCodes",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CacheWriteTokens",
                table: "AiConversationMessages",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CachedInputTokens",
                table: "AiConversationMessages",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PricingPolicyVersion",
                table: "AiConversationMessages",
                type: "TEXT",
                maxLength: 80,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "CalculatedQuantity",
                table: "AiConversationExchanges",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PricingPolicyVersion",
                table: "AiConversationExchanges",
                type: "TEXT",
                maxLength: 80,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "UsageFallbackApplied",
                table: "AiConversationExchanges",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "IdentityReauthorizationGrants",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    HandleHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    UserProfileId = table.Column<int>(type: "INTEGER", nullable: false),
                    InitiatingUserSessionId = table.Column<int>(type: "INTEGER", nullable: false),
                    TargetUserIdentityId = table.Column<int>(type: "INTEGER", nullable: false),
                    VerifiedUserIdentityId = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    ConsumedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IdentityReauthorizationGrants", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IdentityReauthorizationGrants_UserProfiles_UserProfileId",
                        column: x => x.UserProfileId,
                        principalTable: "UserProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UserSessions_UserIdentityId",
                table: "UserSessions",
                column: "UserIdentityId");

            migrationBuilder.CreateIndex(
                name: "IX_AuthLoginCodes_UserIdentityId",
                table: "AuthLoginCodes",
                column: "UserIdentityId");

            migrationBuilder.CreateIndex(
                name: "IX_IdentityReauthorizationGrants_HandleHash",
                table: "IdentityReauthorizationGrants",
                column: "HandleHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IdentityReauthorizationGrants_TargetUserIdentityId",
                table: "IdentityReauthorizationGrants",
                column: "TargetUserIdentityId");

            migrationBuilder.CreateIndex(
                name: "IX_IdentityReauthorizationGrants_UserProfileId_InitiatingUserSessionId_ExpiresAt",
                table: "IdentityReauthorizationGrants",
                columns: new[] { "UserProfileId", "InitiatingUserSessionId", "ExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "IX_IdentityReauthorizationGrants_VerifiedUserIdentityId",
                table: "IdentityReauthorizationGrants",
                column: "VerifiedUserIdentityId");

            migrationBuilder.AddForeignKey(
                name: "FK_AuthLoginCodes_UserIdentities_UserIdentityId",
                table: "AuthLoginCodes",
                column: "UserIdentityId",
                principalTable: "UserIdentities",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_UserSessions_UserIdentities_UserIdentityId",
                table: "UserSessions",
                column: "UserIdentityId",
                principalTable: "UserIdentities",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AuthLoginCodes_UserIdentities_UserIdentityId",
                table: "AuthLoginCodes");

            migrationBuilder.DropForeignKey(
                name: "FK_UserSessions_UserIdentities_UserIdentityId",
                table: "UserSessions");

            migrationBuilder.DropTable(
                name: "IdentityReauthorizationGrants");

            migrationBuilder.DropIndex(
                name: "IX_UserSessions_UserIdentityId",
                table: "UserSessions");

            migrationBuilder.DropIndex(
                name: "IX_AuthLoginCodes_UserIdentityId",
                table: "AuthLoginCodes");

            migrationBuilder.DropColumn(
                name: "UserIdentityId",
                table: "UserSessions");

            migrationBuilder.DropColumn(
                name: "TargetUserIdentityId",
                table: "AuthStates");

            migrationBuilder.DropColumn(
                name: "UserIdentityId",
                table: "AuthLoginCodes");

            migrationBuilder.DropColumn(
                name: "CacheWriteTokens",
                table: "AiConversationMessages");

            migrationBuilder.DropColumn(
                name: "CachedInputTokens",
                table: "AiConversationMessages");

            migrationBuilder.DropColumn(
                name: "PricingPolicyVersion",
                table: "AiConversationMessages");

            migrationBuilder.DropColumn(
                name: "CalculatedQuantity",
                table: "AiConversationExchanges");

            migrationBuilder.DropColumn(
                name: "PricingPolicyVersion",
                table: "AiConversationExchanges");

            migrationBuilder.DropColumn(
                name: "UsageFallbackApplied",
                table: "AiConversationExchanges");
        }
    }
}
