using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class AccountPlatforms : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsMcpLogin",
                table: "AuthStates",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsMcpLogin",
                table: "AuthLoginCodes",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastSignInPlatform",
                table: "UserProfiles",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SignupPlatform",
                table: "UserProfiles",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "StayedLocalAt",
                table: "UserProfiles",
                type: "datetimeoffset",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsMcpLogin",
                table: "AuthStates");

            migrationBuilder.DropColumn(
                name: "IsMcpLogin",
                table: "AuthLoginCodes");

            migrationBuilder.DropColumn(
                name: "LastSignInPlatform",
                table: "UserProfiles");

            migrationBuilder.DropColumn(
                name: "SignupPlatform",
                table: "UserProfiles");

            migrationBuilder.DropColumn(
                name: "StayedLocalAt",
                table: "UserProfiles");
        }
    }
}
