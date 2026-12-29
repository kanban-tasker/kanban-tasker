using KanbanTasker.DataAccess;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Sqlite.Migrations;

[DbContext(typeof(KanbanDbContext))]
[Migration("20260801120010_AddAppleDeletionReauthorizationGrants")]
public sealed class AddAppleDeletionReauthorizationGrants : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "NonceHash",
            table: "AuthStates",
            type: "TEXT",
            maxLength: 128,
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<int>(
            name: "UserSessionId",
            table: "AuthStates",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "AppleDeletionReauthorizationGrants",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                HandleHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                UserProfileId = table.Column<int>(type: "INTEGER", nullable: false),
                UserSessionId = table.Column<int>(type: "INTEGER", nullable: false),
                ProtectedAuthorizationCode = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: false),
                AuthorizationCodeClient = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                AppleIssuer = table.Column<string>(type: "TEXT", maxLength: 260, nullable: false),
                AppleSubject = table.Column<string>(type: "TEXT", maxLength: 260, nullable: false),
                ExpiresAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                ConsumedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AppleDeletionReauthorizationGrants", x => x.Id);
                table.ForeignKey(
                    name: "FK_AppleDeletionReauthorizationGrants_UserProfiles_UserProfileId",
                    column: x => x.UserProfileId,
                    principalTable: "UserProfiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AppleDeletionReauthorizationGrants_HandleHash",
            table: "AppleDeletionReauthorizationGrants",
            column: "HandleHash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_AppleDeletionReauthorizationGrants_UserProfileId_UserSessionId_ExpiresAt",
            table: "AppleDeletionReauthorizationGrants",
            columns: new[] { "UserProfileId", "UserSessionId", "ExpiresAt" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "AppleDeletionReauthorizationGrants");

        migrationBuilder.DropColumn(name: "NonceHash", table: "AuthStates");
        migrationBuilder.DropColumn(name: "UserSessionId", table: "AuthStates");
    }
}
