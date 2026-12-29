using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AppAnnouncementBanner : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AppAnnouncements",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Title = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    Body = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    Severity = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Placement = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Audience = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    StartsAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    EndsAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    Dismissible = table.Column<bool>(type: "INTEGER", nullable: false),
                    ActionText = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                    ActionUrl = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    ArchivedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    CreatedByUserProfileId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppAnnouncements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AppAnnouncements_UserProfiles_CreatedByUserProfileId",
                        column: x => x.CreatedByUserProfileId,
                        principalTable: "UserProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "AppAnnouncementDismissals",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AnnouncementId = table.Column<long>(type: "INTEGER", nullable: false),
                    UserProfileId = table.Column<int>(type: "INTEGER", nullable: false),
                    DismissedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppAnnouncementDismissals", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AppAnnouncementDismissals_AppAnnouncements_AnnouncementId",
                        column: x => x.AnnouncementId,
                        principalTable: "AppAnnouncements",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_AppAnnouncementDismissals_UserProfiles_UserProfileId",
                        column: x => x.UserProfileId,
                        principalTable: "UserProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AppAnnouncementDismissals_AnnouncementId_UserProfileId",
                table: "AppAnnouncementDismissals",
                columns: new[] { "AnnouncementId", "UserProfileId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AppAnnouncementDismissals_UserProfileId",
                table: "AppAnnouncementDismissals",
                column: "UserProfileId");

            migrationBuilder.CreateIndex(
                name: "IX_AppAnnouncements_CreatedByUserProfileId",
                table: "AppAnnouncements",
                column: "CreatedByUserProfileId");

            migrationBuilder.CreateIndex(
                name: "IX_AppAnnouncements_Placement_Audience_ArchivedAt_StartsAt_EndsAt",
                table: "AppAnnouncements",
                columns: new[] { "Placement", "Audience", "ArchivedAt", "StartsAt", "EndsAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AppAnnouncementDismissals");

            migrationBuilder.DropTable(
                name: "AppAnnouncements");
        }
    }
}
