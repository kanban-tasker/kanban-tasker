using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class AddMicrosoftTodoOwnership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "Generation",
                table: "MicrosoftTodoConnections",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "RefreshAttempt",
                table: "MicrosoftTodoConnections",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<DateTime>(
                name: "RefreshLeaseExpiresAt",
                table: "MicrosoftTodoConnections",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "MicrosoftTodoConnectionGeneration",
                table: "AuthStates",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MicrosoftTodoConnectionStates",
                columns: table => new
                {
                    UserProfileId = table.Column<int>(type: "int", nullable: false),
                    Generation = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MicrosoftTodoConnectionStates", x => x.UserProfileId);
                    table.ForeignKey(
                        name: "FK_MicrosoftTodoConnectionStates_UserProfiles_UserProfileId",
                        column: x => x.UserProfileId,
                        principalTable: "UserProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MicrosoftTodoConnectionStates");

            migrationBuilder.DropColumn(
                name: "Generation",
                table: "MicrosoftTodoConnections");

            migrationBuilder.DropColumn(
                name: "RefreshAttempt",
                table: "MicrosoftTodoConnections");

            migrationBuilder.DropColumn(
                name: "RefreshLeaseExpiresAt",
                table: "MicrosoftTodoConnections");

            migrationBuilder.DropColumn(
                name: "MicrosoftTodoConnectionGeneration",
                table: "AuthStates");
        }
    }
}
